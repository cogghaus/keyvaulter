using System.Collections.Concurrent;

namespace Keyvaulter.Tests;

/// <summary>The Linux helper that owns the clipboard while a copied secret is on it.</summary>
public class ClipboardHolderTests
{
    private const string Fake = "fake-value-for-tests-\u00e9-1";
    private static readonly string Encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(Fake));

    /// <summary>Stdin that blocks when it runs out of lines, like an open pipe, unless it was ended.</summary>
    private sealed class Pipe : TextReader
    {
        private readonly BlockingCollection<string> _lines = new();
        public Pipe(bool open, params string[] lines)
        {
            foreach (var l in lines) _lines.Add(l);
            if (!open) _lines.CompleteAdding();
        }
        /// <summary>End the input, so no pool thread stays blocked on it after the test.</summary>
        protected override void Dispose(bool disposing) => _lines.CompleteAdding();
        public override string? ReadLine() => _lines.TryTake(out var l, Timeout.Infinite) ? l : null;
    }

    private sealed class FakeOwnership : IClipboardOwnership
    {
        public string? Current { get; private set; }
        public Exception? OwnFail { get; set; }
        public Exception? ReleaseFail { get; set; }
        public int Releases { get; private set; }
        public bool Disposed { get; private set; }
        public TimeSpan Served { get; private set; }
        public Action<FakeOwnership>? OnServe { get; set; }
        private bool _ours;

        public void Own(byte[] utf8)
        {
            if (OwnFail != null) throw OwnFail;
            Current = Encoding.UTF8.GetString(utf8);
            _ours = true;
        }

        public void CopyElsewhere(string text)
        {
            Current = text;
            _ours = false;
        }

        public bool Serve(TimeSpan max)
        {
            Served += max;
            OnServe?.Invoke(this);
            return _ours;
        }

        public bool Release()
        {
            Releases++;
            if (ReleaseFail != null) throw ReleaseFail;
            if (_ours) Current = null;
            _ours = false;
            return true;
        }

        /// <summary>Whether a new connection works after the first one is lost.</summary>
        public bool Reconnects { get; set; }

        public bool ClearIfHolding(byte[] utf8)
        {
            if (!Reconnects) return false;
            if (Current == Encoding.UTF8.GetString(utf8)) Current = null;
            return true;
        }

        public void Dispose() => Disposed = true;
    }

    private readonly FakeOwnership _clip = new();
    private readonly StringWriter _out = new() { NewLine = "\n" };
    private TimeSpan _armedAt;

    /// <summary>The fake clock moves only while the holder serves, and only once it was given a delay.</summary>
    private int Run(TextReader input, CancellationToken stop = default, bool clockRunsUnarmed = false)
    {
        using var ended = input;
        var clock = TimeSpan.Zero;
        var seen = TimeSpan.Zero;
        return ClipboardHolder.Run(input, _out, () => _clip, () =>
        {
            var armed = _out.ToString().Contains("armed\n");
            if (armed || clockRunsUnarmed) clock += _clip.Served - seen;
            else Thread.Sleep(1);
            seen = _clip.Served;
            if (armed && _armedAt == default) _armedAt = _clip.Served;
            return clock;
        }, stop);
    }

    [Fact]
    public void Holds_the_value_for_the_delay_then_clears()
    {
        string? during = null;
        _clip.OnServe = c => during = c.Current;
        var code = Run(new Pipe(true, Encoded, "after 3"));

        Assert.Equal(0, code);
        Assert.Equal("set\narmed\n", _out.ToString());
        Assert.Equal(Fake, during);
        Assert.Null(_clip.Current);
        Assert.InRange((_clip.Served - _armedAt).TotalSeconds, 2.5, 3.5);
        Assert.True(_clip.Disposed);
    }

    [Fact]
    public void Leaves_the_clipboard_alone_when_something_else_was_copied_since()
    {
        _clip.OnServe = c => { if (_out.ToString().Contains("armed")) c.CopyElsewhere("the user's own copy"); };
        var code = Run(new Pipe(true, Encoded, "after 3"));

        Assert.Equal(0, code);
        Assert.Equal("the user's own copy", _clip.Current);
        Assert.Equal(0, _clip.Releases);
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("after 0")]
    [InlineData("after 3601")]
    [InlineData("after -5")]
    [InlineData("nonsense")]
    public void Clears_at_once_when_told_to_or_when_the_delay_makes_no_sense(string line)
    {
        Assert.Equal(0, Run(new Pipe(true, Encoded, line)));
        Assert.Null(_clip.Current);
        Assert.Equal(1, _clip.Releases);
        Assert.Equal("set\ncleared\n", _out.ToString());
    }

    [Fact]
    public void Clears_at_once_when_the_command_dies_before_giving_a_delay()
    {
        Assert.Equal(0, Run(new Pipe(false, Encoded)));
        Assert.Null(_clip.Current);
        Assert.Equal(1, _clip.Releases);
    }

    [Fact]
    public void Clears_when_no_delay_arrives_in_time()
    {
        Run(new Pipe(true, Encoded), clockRunsUnarmed: true);
        Assert.Null(_clip.Current);
        Assert.Equal(1, _clip.Releases);
        Assert.True(_clip.Served >= ClipboardHolder.CommandWait - TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Clears_early_when_asked_to_stop()
    {
        using var stop = new CancellationTokenSource();
        _clip.OnServe = _ => { if (_out.ToString().Contains("armed")) stop.Cancel(); };
        Assert.Equal(0, Run(new Pipe(true, Encoded, "after 3600"), stop.Token));
        Assert.Null(_clip.Current);
        Assert.True((_clip.Served - _armedAt).TotalSeconds < 5);
    }

    [Fact]
    public void Clears_at_once_when_told_to_after_the_delay_was_given()
    {
        // Real time per slice, so the thread that reads "clear" gets to run before the fake delay is over.
        _clip.OnServe = _ => { if (_out.ToString().Contains("armed")) Thread.Sleep(2); };
        Assert.Equal(0, Run(new Pipe(true, Encoded, "after 3600", "clear")));
        Assert.Null(_clip.Current);
        Assert.Equal("set\narmed\ncleared\n", _out.ToString());
        Assert.True((_clip.Served - _armedAt).TotalSeconds < 3000);
    }

    [Fact]
    public void Keeps_holding_when_the_command_ends_after_giving_the_delay()
    {
        Assert.Equal(0, Run(new Pipe(false, Encoded, "after 60")));
        Assert.InRange((_clip.Served - _armedAt).TotalSeconds, 59, 61);
        Assert.Equal("set\narmed\n", _out.ToString());
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 4)]
    public void Clears_over_a_new_connection_when_the_display_connection_is_lost(bool reconnects, int expected)
    {
        _clip.Reconnects = reconnects;
        _clip.ReleaseFail = new InvalidOperationException("lost");
        _clip.OnServe = _ => { if (_out.ToString().Contains("armed")) throw new InvalidOperationException("lost"); };
        Assert.Equal(expected, Run(new Pipe(true, Encoded, "after 30")));
        Assert.Equal(reconnects ? null : Fake, _clip.Current);
    }

    [Fact]
    public void Says_unavailable_with_the_cause_when_there_is_no_clipboard()
    {
        var code = ClipboardHolder.Run(new Pipe(true, Encoded), _out,
            () => throw new ClipboardUnavailableException("no display"), () => TimeSpan.Zero, default);
        Assert.Equal(4, code);
        Assert.Equal("unavailable no display\n", _out.ToString());
    }

    [Theory]
    [InlineData(false, "failed-clean\n")]
    [InlineData(true, "failed\n")]
    public void Says_whether_anything_is_left_when_setting_fails_and_never_the_value(bool releaseFails, string expected)
    {
        _clip.OwnFail = new InvalidOperationException(Fake);
        if (releaseFails) _clip.ReleaseFail = new InvalidOperationException(Fake);
        Assert.Equal(4, Run(new Pipe(true, Encoded)));
        Assert.Equal(expected, _out.ToString());
    }

    [Fact]
    public void A_failed_clear_after_the_delay_is_exit_4_and_silent()
    {
        _clip.ReleaseFail = new InvalidOperationException(Fake);
        Assert.Equal(4, Run(new Pipe(true, Encoded, "after 1")));
        Assert.Equal("set\narmed\n", _out.ToString());
    }

    [Fact]
    public void Ends_without_touching_the_clipboard_when_it_gets_no_value()
    {
        Assert.Equal(2, Run(new Pipe(false)));
        Assert.Null(_clip.Current);
        Assert.Equal("", _out.ToString());
    }
}
