using System.Text.Json;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Brain;

namespace SpotCheck.Phone.Core.Settings;

public enum AppMode
{
    Unset,
    Spotter,
    Companion,
}

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

/// <summary>Small values that survive a restart. Not for secrets.</summary>
public interface IKeyValueStore
{
    public string? Read(string key);

    /// <summary>Null removes the value.</summary>
    public void Write(string key, string? value);
}

/// <summary>What this phone remembers. None of it belongs to an account, so signing out keeps it.</summary>
public sealed class DeviceSettings(IKeyValueStore store)
{
    public AppMode Mode
    {
        get => this.ReadEnum<AppMode>("mode");
        set => store.Write("mode", value.ToString());
    }

    public ThemeChoice Theme
    {
        get => this.ReadEnum<ThemeChoice>("theme");
        set => store.Write("theme", value.ToString());
    }

    /// <summary>Null until the lifter has connected to a Brain.</summary>
    public BrainAddress? Brain
    {
        get => BrainAddress.TryParse(store.Read("brain_url"));
        set => store.Write("brain_url", value?.BaseUrl);
    }

    /// <summary>Kept from the last time the Brain was asked, so the sign-in can be renewed while the Brain is down.</summary>
    public SignInProvider? Provider
    {
        get
        {
            try
            {
                return store.Read("sign_in_provider") is { } json ? JsonSerializer.Deserialize<SignInProvider>(json) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
        set => store.Write("sign_in_provider", value is null ? null : JsonSerializer.Serialize(value));
    }

    /// <summary>
    /// The last person signed out, so the provider must ask who is next instead of reusing its own cookie.
    /// Remembered on disk, because the app may be closed in between.
    /// </summary>
    public bool AskWhoIsSigningIn
    {
        get => store.Read("ask_who") is not null;
        set => store.Write("ask_who", value ? "yes" : null);
    }

    private TEnum ReadEnum<TEnum>(string key)
        where TEnum : struct, Enum
    {
        return Enum.TryParse(store.Read(key), out TEnum value) && Enum.IsDefined(value) ? value : default;
    }
}
