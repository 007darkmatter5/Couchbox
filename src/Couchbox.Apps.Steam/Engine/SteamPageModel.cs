using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Steam;

/// <summary>
/// The page of the Steam tile before Steam is signed in (0.6.65): one short TV screen with the one thing to know, a gentle heads-up about adult and
/// family accounts, and two buttons. Controller and remote: Up, Down, Left and Right move, OK presses, Back is the launcher's (Home).
/// </summary>
public sealed class SteamPageModel : INavPage
{
    public const string Title = "Sign in to Steam";
    public const string QrText = "When Steam opens, scan the QR code with the Steam app on your phone.";
    public const string AccountText = "Heads-up: an adult account opens everything on it, including purchases and chat. For children, a Steam family or child account is a better fit.";
    public const string OpenId = "open";
    public const string NotNowId = "notnow";
    public const string OpenLabel = "Open Steam";
    public const string NotNowLabel = "Not now";

    private int _focus;

    public event Action? Changed;

    /// <summary>Raised when Open Steam is pressed.</summary>
    public event Action? OpenRequested;

    /// <summary>Raised when Not now is pressed (back to Home).</summary>
    public event Action? CancelRequested;

    public IReadOnlyList<AppButton> Buttons { get; } = [new(OpenId, OpenLabel), new(NotNowId, NotNowLabel)];

    public string FocusId => Buttons[Math.Clamp(_focus, 0, Buttons.Count - 1)].Id;

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
            case NavCommand.Left:
                _focus = Math.Max(0, _focus - 1);
                break;
            case NavCommand.Down:
            case NavCommand.Right:
                _focus = Math.Min(Buttons.Count - 1, _focus + 1);
                break;
            case NavCommand.Select:
                Press(FocusId);
                break;
            default:
                // Back, Home and Menu are the launcher's.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on a button.</summary>
    public void Activate(string id)
    {
        var index = Buttons.ToList().FindIndex(b => b.Id == id);
        if (index >= 0)
        {
            _focus = index;
            Press(id);
            Changed?.Invoke();
        }
    }

    private void Press(string id)
    {
        if (id == OpenId)
        {
            OpenRequested?.Invoke();
        }
        else
        {
            CancelRequested?.Invoke();
        }
    }
}
