namespace Keyvaulter.Tests;

/// <summary>Records every raw clipboard call, in order, and can fail a chosen call (the Nth call of an operation).</summary>
internal sealed class FakeClipboardApi : IClipboardApi
{
    private readonly List<(string Op, int Occurrence)> _failures = new();
    private readonly Dictionary<string, int> _counts = new();

    public List<string> Log { get; } = new();
    public uint Sequence { get; set; } = 7;

    public FakeClipboardApi FailOn(string op, int occurrence = 1)
    {
        _failures.Add((op, occurrence));
        return this;
    }

    private void Record(string entry, string op)
    {
        Log.Add(entry);
        _counts[op] = _counts.GetValueOrDefault(op) + 1;
        if (_failures.Contains((op, _counts[op]))) throw new InvalidOperationException("fake failure in " + op);
    }

    public void Open(bool ownerWindow) => Record(ownerWindow ? "open:owner" : "open:plain", "open");
    public void Empty() => Record("empty", "empty");
    public void SetFormat(string name, uint dword) => Record($"format:{name}={dword}", "format:" + name);
    public void SetText(string value) => Record("text", "text"); // the value itself is never logged
    public void Close() => Record("close", "close");

    public uint SequenceNumber()
    {
        Record("seq", "seq");
        return Sequence;
    }

    public int Count(string entry) => Log.Count(e => e == entry);
}

public class ClipboardApiTests
{
    private const string Fake = "fake-value-for-tests-1";
    private const string Exclude = "ExcludeClipboardContentFromMonitorProcessing";
    private const string History = "CanIncludeInClipboardHistory";
    private const string Cloud = "CanUploadToCloudClipboard";

    // ---- Put: order ----

    [Fact]
    public void Put_sets_the_three_exclusion_formats_before_the_text()
    {
        var api = new FakeClipboardApi();
        new Win32SecretClipboard(api).Put(Fake);

        Assert.Equal(new[]
        {
            "open:owner", "empty",
            $"format:{Exclude}=0", $"format:{History}=0", $"format:{Cloud}=0",
            "text", "close", "seq",
        }, api.Log);
    }

    [Fact]
    public void Put_sets_the_two_DWORD_formats_to_zero()
    {
        var api = new FakeClipboardApi();
        new Win32SecretClipboard(api).Put(Fake);

        Assert.Contains($"format:{History}=0", api.Log);
        Assert.Contains($"format:{Cloud}=0", api.Log);
    }

    [Fact]
    public void Put_returns_the_sequence_number_read_after_the_clipboard_is_closed()
    {
        var api = new FakeClipboardApi { Sequence = 4242 };
        var seq = new Win32SecretClipboard(api).Put(Fake);

        Assert.Equal((uint)4242, seq);
        Assert.Equal("close", api.Log[^2]);
        Assert.Equal("seq", api.Log[^1]);
    }

    // ---- Put: failures leave nothing of ours behind ----

    [Theory]
    [InlineData("empty")]
    [InlineData("format:" + Exclude)]
    [InlineData("format:" + History)]
    [InlineData("format:" + Cloud)]
    [InlineData("text")]
    public void Put_failing_at_any_step_empties_the_clipboard_before_the_single_close(string failingOp)
    {
        var api = new FakeClipboardApi().FailOn(failingOp);
        var ex = Assert.Throws<ClipboardSetException>(() => new Win32SecretClipboard(api).Put(Fake));

        Assert.True(ex.Cleared);
        var failedAt = api.Log.FindIndex(e => e == failingOp || e.StartsWith(failingOp + "=", StringComparison.Ordinal));
        var emptiedAgain = api.Log.FindIndex(failedAt + 1, e => e == "empty");
        var closed = api.Log.IndexOf("close");
        Assert.True(emptiedAgain > failedAt, "no EmptyClipboard after the failing step");
        Assert.True(closed > emptiedAgain, "closed before the clean-up empty");
        Assert.Equal(1, api.Count("close"));
        Assert.DoesNotContain("seq", api.Log);
    }

    [Fact]
    public void Put_reports_not_cleared_when_the_clean_up_empty_fails_too_and_still_closes_once()
    {
        var api = new FakeClipboardApi().FailOn("text").FailOn("empty", occurrence: 2);
        var ex = Assert.Throws<ClipboardSetException>(() => new Win32SecretClipboard(api).Put(Fake));

        Assert.False(ex.Cleared);
        Assert.Equal(1, api.Count("close"));
    }

    [Fact]
    public void Put_failing_to_open_touches_nothing_and_closes_nothing()
    {
        var api = new FakeClipboardApi().FailOn("open");
        var ex = Assert.Throws<ClipboardSetException>(() => new Win32SecretClipboard(api).Put(Fake));

        Assert.True(ex.Cleared);
        Assert.Equal(new[] { "open:owner" }, api.Log);
    }

    [Fact]
    public void Put_failing_to_close_makes_a_fresh_clean_up_pass()
    {
        var api = new FakeClipboardApi().FailOn("close");
        var ex = Assert.Throws<ClipboardSetException>(() => new Win32SecretClipboard(api).Put(Fake));

        Assert.True(ex.Cleared);
        var firstClose = api.Log.IndexOf("close");
        Assert.Equal(new[] { "open:plain", "empty", "close" }, api.Log.Skip(firstClose + 1).ToArray());
    }

    [Fact]
    public void The_exception_carries_no_value()
    {
        var api = new FakeClipboardApi().FailOn("text");
        var ex = Assert.Throws<ClipboardSetException>(() => new Win32SecretClipboard(api).Put(Fake));

        Assert.DoesNotContain(Fake, ex.Message);
        Assert.Null(ex.InnerException);
    }

    // ---- ClearIfUnchanged ----

    [Fact]
    public void ClearIfUnchanged_reads_the_sequence_while_open_and_empties_on_a_match()
    {
        var api = new FakeClipboardApi { Sequence = 55 };
        var cleared = new Win32SecretClipboard(api).ClearIfUnchanged(55);

        Assert.True(cleared);
        Assert.Equal(new[] { "open:plain", "seq", "empty", "close" }, api.Log);
    }

    [Fact]
    public void ClearIfUnchanged_leaves_the_clipboard_alone_on_a_mismatch()
    {
        var api = new FakeClipboardApi { Sequence = 56 };
        var cleared = new Win32SecretClipboard(api).ClearIfUnchanged(55);

        Assert.False(cleared);
        Assert.Equal(new[] { "open:plain", "seq", "close" }, api.Log);
    }

    [Fact]
    public void ClearIfUnchanged_closes_once_even_when_the_empty_fails()
    {
        var api = new FakeClipboardApi { Sequence = 55 }.FailOn("empty");

        Assert.Throws<InvalidOperationException>(() => new Win32SecretClipboard(api).ClearIfUnchanged(55));
        Assert.Equal(1, api.Count("close"));
    }
}
