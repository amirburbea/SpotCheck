using System.Text;
using Android.Content;
using Android.Security.Keystore;
using AndroidX.Biometric;
using AndroidX.Core.Content;
using AndroidX.Fragment.App;
using AndroidX.Lifecycle;
using Java.Security;
using Java.Security.Spec;
using Javax.Crypto;
using Javax.Crypto.Spec;
using SpotCheck.Phone.Core.Account;
using CipherMode = Javax.Crypto.CipherMode;

namespace SpotCheck.Phone.App;

/// <summary>
/// The phone's secure chip holds an RSA key that only opens after a fingerprint or screen lock.
/// Sealing uses the public half, so a renewed token can be saved again without asking.
/// </summary>
internal sealed class AndroidTokenVault : ITokenVault
{
    private const string Provider = "AndroidKeyStore", Alias = "spotcheck_sign_in";
    private const string RsaMode = "RSA/ECB/OAEPWithSHA-256AndMGF1Padding", AesMode = "AES/GCM/NoPadding";
    private const int OpenForSeconds = 15;
    private const int Allowed = BiometricManager.Authenticators.BiometricStrong | BiometricManager.Authenticators.DeviceCredential;
    private readonly Context _context = Platform.AppContext;
    private readonly ISharedPreferences _store = Platform.AppContext.GetSharedPreferences("spotcheck_vault", FileCreationMode.Private)!;

    public bool HasToken => this._store.Contains("key") && this._store.Contains("token") && this._store.Contains("iv");
    public bool CanAsk => BiometricManager.From(this._context).CanAuthenticate(Allowed) == BiometricManager.BiometricSuccess;

    public async Task<bool> SaveAsync(string refreshToken)
    {
        if (!await AskAsync("Save sign-in", "Confirm with your fingerprint or screen lock").ConfigureAwait(false))
        {
            return false;
        }
        this.Replace(refreshToken);
        return true;
    }

    public void Replace(string refreshToken)
    {
        KeyGenerator generator = KeyGenerator.GetInstance("AES")!;
        generator.Init(256);
        ISecretKey key = generator.GenerateKey()!;
        Cipher aes = Cipher.GetInstance(AesMode)!;
        aes.Init(CipherMode.EncryptMode, key);
        byte[] token = aes.DoFinal(Encoding.UTF8.GetBytes(refreshToken))!;
        Cipher rsa = Cipher.GetInstance(RsaMode)!;
        rsa.Init(CipherMode.EncryptMode, OpenKeys().Public, Oaep());
        this._store.Edit()!
            .PutString("key", Convert.ToBase64String(rsa.DoFinal(key.GetEncoded())!))!
            .PutString("token", Convert.ToBase64String(token))!
            .PutString("iv", Convert.ToBase64String(aes.GetIV()!))!
            .Apply();
    }

    public async Task<string?> UnlockAsync()
    {
        if (!await AskAsync("Unlock SpotCheck", "Confirm it's you to restore your sign-in").ConfigureAwait(false))
        {
            return null;
        }
        try
        {
            Cipher rsa = Cipher.GetInstance(RsaMode)!;
            rsa.Init(CipherMode.DecryptMode, OpenKeys().Private, Oaep());
            byte[] key = rsa.DoFinal(this.Read("key"))!;
            Cipher aes = Cipher.GetInstance(AesMode)!;
            aes.Init(CipherMode.DecryptMode, new SecretKeySpec(key, "AES"), new GCMParameterSpec(128, this.Read("iv")));
            return Encoding.UTF8.GetString(aes.DoFinal(this.Read("token"))!);
        }
        catch (UserNotAuthenticatedException)
        {
            // Took longer than the key stays open. The saved sign-in is fine.
            throw new InvalidOperationException("That took too long. Try again.");
        }
        catch (GeneralSecurityException)
        {
            throw new SavedSignInLostException();
        }
    }

    /// <summary>The key goes too. After the screen lock is removed it never opens again, and a new one is made when needed.</summary>
    public void Clear()
    {
        this._store.Edit()!.Clear()!.Apply();
        KeyStore store = OpenStore();
        if (store.ContainsAlias(Alias))
        {
            store.DeleteEntry(Alias);
        }
    }

    private byte[] Read(string name) => Convert.FromBase64String(this._store.GetString(name, null) ?? throw new SavedSignInLostException());

    private static OAEPParameterSpec Oaep() => new("SHA-256", "MGF1", MGF1ParameterSpec.Sha1, PSource.PSpecified.Default);

    private static KeyStore OpenStore()
    {
        KeyStore store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        return store;
    }

    private static KeyPair OpenKeys()
    {
        KeyStore store = OpenStore();
        if (store.GetKey(Alias, null) is { } existing && store.GetCertificate(Alias)?.PublicKey is { } known)
        {
            return new KeyPair(known, Android.Runtime.Extensions.JavaCast<IPrivateKey>(existing));
        }
        KeyPairGenerator generator = KeyPairGenerator.GetInstance(KeyProperties.KeyAlgorithmRsa, Provider)!;
        generator.Initialize(new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetKeySize(2048)!
            .SetDigests(KeyProperties.DigestSha256, KeyProperties.DigestSha1)!
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingRsaOaep)!
            .SetUserAuthenticationRequired(true)!
            .SetUserAuthenticationParameters(OpenForSeconds, (int)(KeyPropertiesAuthType.BiometricStrong | KeyPropertiesAuthType.DeviceCredential))!
            .Build()!);
        return generator.GenerateKeyPair()!;
    }

    /// <summary>False if the user backed out.</summary>
    private static Task<bool> AskAsync(string title, string subtitle) => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        FragmentActivity activity = await GetVisibleActivityAsync();
        Answer answer = new();
        new BiometricPrompt(activity, ContextCompat.GetMainExecutor(activity)!, answer).Authenticate(
            new BiometricPrompt.PromptInfo.Builder().SetTitle(title).SetSubtitle(subtitle).SetAllowedAuthenticators(Allowed).Build());
        return await answer.Done.Task;
    });

    /// <summary>
    /// Waits until the app is in front. Behind the lock screen, for example, Android drops the prompt without
    /// an answer. Call it on the main thread.
    /// </summary>
    private static async Task<FragmentActivity> GetVisibleActivityAsync()
    {
        while (true)
        {
            if (Platform.CurrentActivity is FragmentActivity activity && activity.Lifecycle.CurrentState.IsAtLeast(Lifecycle.State.Resumed!))
            {
                return activity;
            }
            TaskCompletionSource resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? sender, ActivityStateChangedEventArgs e)
            {
                if (e.State == ActivityState.Resumed)
                {
                    resumed.TrySetResult();
                }
            }

            Platform.ActivityStateChanged += OnChanged;
            try
            {
                await resumed.Task;
            }
            finally
            {
                Platform.ActivityStateChanged -= OnChanged;
            }
        }
    }

    private sealed class Answer : BiometricPrompt.AuthenticationCallback
    {
        public TaskCompletionSource<bool> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult result) => this.Done.TrySetResult(true);

        public override void OnAuthenticationError(int errorCode, Java.Lang.ICharSequence errString)
        {
            if (errorCode is BiometricPrompt.ErrorUserCanceled or BiometricPrompt.ErrorNegativeButton or BiometricPrompt.ErrorCanceled or BiometricPrompt.ErrorTimeout)
            {
                this.Done.TrySetResult(false);
            }
            else
            {
                this.Done.TrySetException(new InvalidOperationException(errString.ToString()));
            }
        }
    }
}
