namespace Couchbox.Launcher.Games;

/// <summary>
/// What a keyboard Enter does on the share keyboard, after the duplicate
/// copy of that press has been removed. A pad press is not this path.
/// </summary>
public static class SetupTyping
{
    public const string KeyboardSource = "keyboard-mouse";

    public static bool IsKeyboard(string? source) =>
        string.Equals(source, KeyboardSource, StringComparison.Ordinal);

    /// <summary>The first key finishes the field. Any other key is typed.</summary>
    public static bool FinishesField(string firstKeyId, string focusId) =>
        firstKeyId.Length == 0 || focusId == firstKeyId;
}
