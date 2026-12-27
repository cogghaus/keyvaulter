namespace Keyvaulter.Tests;

/// <summary>The command's side of the Linux clipboard, with a fake helper process.</summary>
public class HolderSecretClipboardTests
{
    private const string Fake = "fake-value-for-tests-\u00e9-1";

    private sealed class FakeHolder(params string?[] replies) : IHolderProcess
    {
        private readonly Queue<string?> _replies = new(replies);
        public List<string> Sent { get; } = new();
        public bool InputClosed { get; private set; }
        public Exception? WriteFail { get; set; }
        public int Id => 4242;
        public void WriteLine(string line)
        {
            if (WriteFail != null) throw WriteFail;
            Sent.Add(line);
        }
        public string? ReadLine(TimeSpan timeout) => _replies.Count > 0 ? _replies.Dequeue() : null;
        public void CloseInput() => InputClosed = true;
    }

    private static (int Code, FakeIO IO) Copy(Func<IHolderProcess> start)
    {
        var io = new FakeIO();
        var target = new FakeTarget().Seed("prod", "alpha", "MY_KEY", Fake);
        var clip = new HolderSecretClipboard(start);
        var app = new App(io, Harness.DefaultConfig, _ => target, () => DateTime.Now, Harness.Version, clip, clip);
        return (app.RunAsync(new[] { "copy", "-i", "MY_KEY", "--clear", "7" }).Result, io);
    }

    [Fact]
    public void Copy_sends_the_value_then_the_delay()
    {
        var h = new FakeHolder("set", "armed");
        var (code, io) = Copy(() => h);

        Assert.Equal(0, code);
        Assert.Equal("Copied MY_KEY, clears in 7s", io.Out.Trim());
        Assert.Equal(new[] { Convert.ToBase64String(Encoding.UTF8.GetBytes(Fake)), "after 7" }, h.Sent);
        Assert.False(h.InputClosed);
    }

    [Theory]
    [InlineData("cleared", "clipboard cleared")]
    [InlineData("failed", "could NOT be cleared")]
    [InlineData(null, "could NOT be cleared")]
    public void An_unconfirmed_delay_clears_at_once_and_exits_4(string? clearReply, string expected)
    {
        var h = new FakeHolder("set", null, clearReply);
        var (code, io) = Copy(() => h);

        Assert.Equal(4, code);
        Assert.Equal("clear", h.Sent[^1]);
        Assert.Contains(expected, io.Err);
        Assert.DoesNotContain("Copied", io.All);
        Assert.DoesNotContain(Fake, io.All);
    }

    [Fact]
    public void A_late_confirmation_is_not_mistaken_for_the_answer_to_clear()
    {
        var (code, io) = Copy(() => new FakeHolder("set", null, "armed", "cleared"));
        Assert.Equal(4, code);
        Assert.Contains("clipboard cleared", io.Err);
    }

    [Fact]
    public void A_reply_that_comes_after_the_timeout_is_read_by_the_next_call()
    {
        var line = new TaskCompletionSource<string?>();
        var reads = 0;
        var replies = new ReplyReader(() => { reads++; return line.Task; });
        Assert.Null(replies.Next(TimeSpan.FromMilliseconds(1)));
        line.SetResult("armed");
        Assert.Equal("armed", replies.Next(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void No_display_is_named_and_exits_4()
    {
        var (code, io) = Copy(() => new FakeHolder("unavailable no X11 display"));
        Assert.Equal(4, code);
        Assert.Contains("the clipboard is not available: no X11 display; nothing was copied", io.Err);
    }

    [Fact]
    public void A_clean_failure_says_cleared()
    {
        var (code, io) = Copy(() => new FakeHolder("failed-clean"));
        Assert.Equal(4, code);
        Assert.Contains("clipboard cleared", io.Err);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData(null)]
    [InlineData("anything else")]
    public void An_unclear_failure_closes_the_helpers_input_and_warns(string? reply)
    {
        var h = new FakeHolder(reply);
        var (code, io) = Copy(() => h);
        Assert.Equal(4, code);
        Assert.True(h.InputClosed);
        Assert.Contains("clear it yourself", io.Err);
    }

    [Fact]
    public void A_helper_that_cannot_start_copies_nothing_and_leaks_nothing()
    {
        var (code, io) = Copy(() => throw new InvalidOperationException(Fake));
        Assert.Equal(4, code);
        Assert.Contains("clipboard cleared", io.Err);
        Assert.DoesNotContain(Fake, io.All);
    }

    [Fact]
    public void A_broken_pipe_leaks_nothing()
    {
        var (code, io) = Copy(() => new FakeHolder { WriteFail = new IOException(Fake) });
        Assert.Equal(4, code);
        Assert.DoesNotContain(Fake, io.All);
    }

    [Fact]
    public void Clearing_content_it_did_not_put_there_is_refused()
    {
        var clip = new HolderSecretClipboard(() => new FakeHolder("set", "cleared"));
        Assert.Throws<InvalidOperationException>(() => clip.ClearIfUnchanged(4242));
        var id = clip.Put(Fake);
        Assert.Throws<InvalidOperationException>(() => clip.ClearIfUnchanged(id + 1));
        Assert.True(clip.ClearIfUnchanged(id));
    }

    [Theory]
    [InlineData("add")]
    [InlineData("rotate")]
    public async Task Clip_with_no_clipboard_is_refused_with_the_cause(string command)
    {
        var h = new Harness();
        if (command == "rotate") h.Target.Seed("prod", "alpha", "MY_KEY");
        h.IO.ClipboardFail = new ClipboardUnavailableException("no X11 display");
        Assert.Equal(3, await h.Run(command, "-i", "-n", "MY_KEY", "--clip"));
        Assert.Contains("the clipboard is not available: no X11 display", h.IO.Err);
        Assert.Equal(0, h.Target.WriteCount);
    }
}
