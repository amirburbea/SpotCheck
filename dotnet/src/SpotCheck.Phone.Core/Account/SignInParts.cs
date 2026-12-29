namespace SpotCheck.Phone.Core.Account;

/// <summary>The sign-in service the Brain trusts, as the Brain describes it.</summary>
public sealed record SignInProvider(string Authority, string ClientId, string? Scope, string MobileRedirectUri, string? DisplayName = null)
{
    public string SignInText => string.IsNullOrWhiteSpace(this.DisplayName) ? "Sign in" : $"Sign in with {this.DisplayName}";
    public string ScopeOrUsual => string.IsNullOrWhiteSpace(this.Scope) ? "openid profile offline_access" : this.Scope;
    public bool IsComplete => !string.IsNullOrWhiteSpace(this.Authority) && !string.IsNullOrWhiteSpace(this.ClientId) && !string.IsNullOrWhiteSpace(this.MobileRedirectUri);

    /// <summary>Whether a sign-in made with <paramref name="other"/> also works here.</summary>
    public bool IsSameAs(SignInProvider? other) => this.Authority.TrimEnd('/') == other?.Authority.TrimEnd('/') && this.ClientId == other.ClientId;
}

/// <summary>The phone's web browser. The app never sees the password.</summary>
public interface ISignInBrowser
{
    /// <summary>Returns the values the provider sent back, or null if the user closed the browser.</summary>
    public Task<IReadOnlyDictionary<string, string>?> SignInAsync(Uri start, Uri returnTo);
}

/// <summary>Keeps one refresh token behind the phone's fingerprint or screen lock.</summary>
public interface ITokenVault
{
    public bool HasToken { get; }

    /// <summary>False on a phone without a screen lock.</summary>
    public bool CanAsk { get; }

    /// <summary>Asks for the fingerprint first. False if the user backed out.</summary>
    public Task<bool> SaveAsync(string refreshToken);

    /// <summary>Replaces the saved token without asking, because a renewed one makes the old one useless.</summary>
    public void Replace(string refreshToken);

    /// <summary>Asks for the fingerprint. Null if the user backed out.</summary>
    /// <exception cref="SavedSignInLostException">It can't be read any more, for example because the screen lock was removed.</exception>
    public Task<string?> UnlockAsync();
    public void Clear();
}

public sealed class SavedSignInLostException() : Exception("The saved sign-in can't be read any more. Sign in again.");

/// <summary>The provider said no. Only <paramref name="isFinal"/> means the saved sign-in is dead.</summary>
public sealed class SignInRefusedException(string message, bool isFinal) : Exception(message)
{
    public bool IsFinal => isFinal;
}
