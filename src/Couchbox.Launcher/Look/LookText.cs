namespace Couchbox.Launcher.Look;

/// <summary>Why a picture was not accepted. None means it was.</summary>
public enum LookFailure
{
    None,
    TooBigFile,
    NotAPicture,
    TooManyPixels,
    Unreadable,
    CouldNotSave,
}

/// <summary>The plain sentences the web page and the TV show, in one place.</summary>
public static class LookText
{
    public const string Saved = "Your picture is set.";
    public const string Reset = "The picture is back to the default.";

    public static string For(LookFailure failure) => failure switch
    {
        LookFailure.None => Saved,
        LookFailure.TooBigFile => "That picture file is too big. Please pick one under 12 MB.",
        LookFailure.NotAPicture => "That is not a PNG or JPG picture. Please pick another one.",
        LookFailure.TooManyPixels => "That picture is too large. Please pick a smaller one.",
        LookFailure.Unreadable => "We could not read that picture. Please pick another one.",
        _ => "We could not save that picture. Please try again.",
    };
}
