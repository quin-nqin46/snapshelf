namespace Clothesline;

/// The configured chord and the OS registration can differ after a conflict.
internal static class HotkeyRegistration
{
    internal readonly record struct Result(bool Applied, HotkeyChord? Registered);

    public static Result Replace(HotkeyChord requested, HotkeyChord? registered,
        Func<HotkeyChord, bool> register, Action unregister)
    {
        if (registered == requested) return new(true, registered);
        if (registered.HasValue) unregister();
        if (register(requested)) return new(true, requested);
        if (registered is { } previous && register(previous)) return new(false, previous);
        return new(false, null);
    }
}
