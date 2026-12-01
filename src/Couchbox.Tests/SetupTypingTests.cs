using Couchbox.Launcher.Games;
using Xunit;

namespace Couchbox.Tests;

public class SetupTypingTests
{
    [Fact]
    public void Enter_on_the_first_key_finishes_and_any_other_key_is_pressed()
    {
        Assert.True(SetupTyping.FinishesField("key:1", "key:1"));
        Assert.False(SetupTyping.FinishesField("key:1", "key:a"));
        Assert.True(SetupTyping.IsKeyboard("keyboard-mouse"));
        Assert.False(SetupTyping.IsKeyboard("gamepad"));
        Assert.False(SetupTyping.IsKeyboard(null));
    }
}
