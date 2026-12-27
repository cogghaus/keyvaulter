using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Keyvaulter;

/// <summary>
/// The Linux clipboard through X11 (libxcb). GNOME on Wayland only lets a program with a focused window use the
/// Wayland clipboard, but its X11 side (Xwayland) works without a window and GNOME keeps the two in step.
/// Not covered by unit tests: it needs a real display. See scripts/smoke-linux-clipboard.sh.
/// </summary>
/// <remarks>
/// GNOME keeps its own copy of the clipboard text and puts it back when the owner exits, so exiting does not clear
/// anything. Giving the selection up explicitly (owner None, while our window still exists) makes GNOME drop that
/// copy too. The X server ignores that request when its timestamp is older than the latest owner change, so using
/// the time we took the clipboard clears it only if it is still ours, with no gap between the check and the clear.
/// </remarks>
internal sealed class X11Clipboard : IClipboardOwnership
{
    /// <summary>Password managers offer this so clipboard history tools skip the content; its data is "secret".</summary>
    internal const string PasswordHint = "x-kde-passwordManagerHint";

    /// <summary>Above this a transfer needs X11's chunked protocol, which is not worth having for secrets.</summary>
    private const int MaxBytes = 200_000;

    /// <summary>Shorter than the wait in HolderSecretClipboard, so the helper can still say why.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private const byte PropertyNotify = 28, SelectionClear = 29, SelectionRequest = 30, SelectionNotify = 31;
    private const uint AtomAtom = 4, AtomInteger = 19, AtomString = 31;
    private const uint None = 0, CurrentTime = 0;

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private readonly IntPtr _c;
    private readonly uint _clientMask, _desktopWindow;
    private readonly uint _window, _clipboard, _targets, _timestamp, _utf8String, _utf8Mime, _textMime, _hint, _incr, _property;
    private byte[] _content = [];
    private bool _textServed;
    private bool _textServedToDesktop;
    private bool _foundNoOwner;
    private bool _ours;
    private uint _since;

    /// <exception cref="ClipboardUnavailableException">No library or no display.</exception>
    public X11Clipboard()
    {
        try
        {
            // libxcb has no timeout of its own, and an Xwayland that never finishes starting would block for good.
            var connect = Task.Run(() => xcb_connect(null, out _));
            if (!connect.Wait(ConnectTimeout)) throw new ClipboardUnavailableException("the X11 display did not answer");
            _c = connect.Result;
        }
        catch (AggregateException ex) when (ex.InnerException is DllNotFoundException)
        {
            throw new ClipboardUnavailableException("libxcb is not installed");
        }
        if (xcb_connection_has_error(_c) != 0)
        {
            xcb_disconnect(_c);
            throw new ClipboardUnavailableException("no X11 display (it needs a desktop session; on Wayland, with Xwayland)");
        }

        var setup = xcb_get_setup(_c);
        var root = (uint)Marshal.ReadInt32(xcb_setup_roots_iterator(setup).Data);
        _clientMask = ~(uint)Marshal.ReadInt32(setup, 16); // resource_id_mask
        _window = xcb_generate_id(_c);
        const ushort inputOnly = 2;
        const uint eventMask = 0x800, propertyChange = 0x400000;
        xcb_create_window(_c, 0, _window, root, -1, -1, 1, 1, 0, inputOnly, 0, eventMask, [propertyChange]);
        _clipboard = Atom("CLIPBOARD");
        _targets = Atom("TARGETS");
        _timestamp = Atom("TIMESTAMP");
        _utf8String = Atom("UTF8_STRING");
        _utf8Mime = Atom("text/plain;charset=utf-8");
        _textMime = Atom("text/plain");
        _hint = Atom(PasswordHint);
        _incr = Atom("INCR");
        _property = Atom("KEYVAULTER");
        _desktopWindow = WindowProperty(root, Atom("_NET_SUPPORTING_WM_CHECK"));
    }

    public void Dispose()
    {
        Array.Clear(_content);
        xcb_disconnect(_c);
    }

    // ---- one-shot use, for --clip ----

    /// <summary>The clipboard text, or null when it holds none.</summary>
    public static string? ReadText()
    {
        using var x = new X11Clipboard();
        return x.Read();
    }

    /// <summary>
    /// Empty the clipboard, whoever owns it. False when text is still there afterwards, or when a Wayland desktop
    /// did not confirm that it dropped its own content, which the X11 side alone cannot show.
    /// </summary>
    public static bool Clear()
    {
        var wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        using var x = new X11Clipboard();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            // Replace the content with empty text, then give the clipboard up. GNOME asks for the text only after
            // it has made us the owner on the Wayland side too, so that request is the confirmation we need. One from
            // another program, such as a clipboard manager, says nothing about the Wayland side.
            x.Own([]);
            var watch = Stopwatch.StartNew();
            var max = wayland ? 1500 : 300;
            bool Confirmed() => wayland ? x._textServedToDesktop : x._textServed;
            while (!Confirmed() && watch.ElapsedMilliseconds < max && x.Serve(TimeSpan.FromMilliseconds(20))) { }
            x.Release();
            if (wayland && !Confirmed()) continue;
            Thread.Sleep(50 * attempt);
            // An owner that does not answer, or answers with something huge, means it is not empty.
            try { if (x.Read() == null) return true; }
            catch (ClipboardUnavailableException) { }
        }
        return false;
    }

    // ---- owning ----

    public void Own(byte[] utf8)
    {
        if (utf8.Length > MaxBytes) throw new InvalidOperationException("the value is too large for the clipboard");
        _content = (byte[])utf8.Clone();
        _textServed = _textServedToDesktop = false;
        _since = ServerTime();
        xcb_set_selection_owner(_c, _window, _clipboard, _since);
        if (Owner() != _window) throw new InvalidOperationException("the clipboard was refused");
        _ours = true;
    }

    public bool Serve(TimeSpan max)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            while (NextEvent() is { } e) Handle(e);
            if (!_ours) return false;
            var left = max - watch.Elapsed;
            if (left > TimeSpan.Zero) WaitReadable(left);
        } while (watch.Elapsed < max);
        while (NextEvent() is { } e) Handle(e);
        return _ours;
    }

    public bool Release()
    {
        // Never claimed it. Time 0 would mean "now" to the X server and clear someone else's content.
        if (_since == CurrentTime) return true;
        xcb_set_selection_owner(_c, None, _clipboard, _since);
        var gone = Owner() != _window; // the round trip also makes sure the request was processed
        _ours = false;
        return gone;
    }

    public bool ClearIfHolding(byte[] utf8)
    {
        // The desktop starts Xwayland again when a program connects; give it a few tries.
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            Thread.Sleep(300);
            try
            {
                using var x = new X11Clipboard();
                var text = x.Read();
                // No owner may only mean that the desktop has not announced its copy yet: Clear waits for it.
                if (text == null) return !x._foundNoOwner || Clear();
                return !Encoding.UTF8.GetBytes(text).AsSpan().SequenceEqual(utf8) || Clear();
            }
            catch (Exception ex) when (ex is ClipboardUnavailableException or InvalidOperationException) { }
        }
        return false;
    }

    private void Handle(byte[] e)
    {
        switch (e[0] & 0x7f)
        {
            // Only a change after we took it: a stale event must not end a newer ownership.
            case SelectionClear when U32(e, 12) == _clipboard && unchecked((int)(U32(e, 4) - _since)) >= 0:
                _ours = false;
                break;
            case SelectionRequest:
                Answer(e);
                break;
        }
    }

    private void Answer(byte[] e)
    {
        uint time = U32(e, 4), requestor = U32(e, 12), selection = U32(e, 16), target = U32(e, 20), property = U32(e, 24);
        if (property == None) property = target; // obsolete clients
        var ok = _ours && selection == _clipboard;

        if (ok && target == _targets)
        {
            uint[] list = [_targets, _timestamp, _utf8Mime, _utf8String, _textMime, _hint];
            xcb_change_property(_c, 0, requestor, property, AtomAtom, 32, (uint)list.Length, MemoryMarshal.AsBytes(list.AsSpan()).ToArray());
        }
        else if (ok && target == _timestamp)
            xcb_change_property(_c, 0, requestor, property, AtomInteger, 32, 1, BitConverter.GetBytes(_since));
        else if (ok && (target == _utf8String || target == _utf8Mime || target == _textMime))
        {
            xcb_change_property(_c, 0, requestor, property, target, 8, (uint)_content.Length, _content);
            _textServed = true;
            // Same X11 client: the window manager's own window and the requestor share their id prefix.
            _textServedToDesktop |= _desktopWindow != None && (requestor & _clientMask) == (_desktopWindow & _clientMask);
        }
        else if (ok && target == _hint)
            xcb_change_property(_c, 0, requestor, property, target, 8, 6, "secret"u8.ToArray());
        else
            property = None;

        var reply = new byte[32];
        reply[0] = SelectionNotify;
        BitConverter.TryWriteBytes(reply.AsSpan(4), time);
        BitConverter.TryWriteBytes(reply.AsSpan(8), requestor);
        BitConverter.TryWriteBytes(reply.AsSpan(12), selection);
        BitConverter.TryWriteBytes(reply.AsSpan(16), target);
        BitConverter.TryWriteBytes(reply.AsSpan(20), property);
        xcb_send_event(_c, 0, requestor, 0, reply);
        xcb_flush(_c);
    }

    // ---- reading ----

    private string? Read()
    {
        // Right after Xwayland starts, the desktop may need a moment to announce the current clipboard.
        for (var i = 0; Owner() == None; i++)
        {
            if (i == 10)
            {
                _foundNoOwner = true;
                return null;
            }
            Thread.Sleep(20);
        }

        // Most programs offer UTF8_STRING; some offer only one of the others.
        // Ask what is offered first: some owners answer any request with whatever they hold, an image too.
        var offered = ReadAs(_targets) is { } list ? MemoryMarshal.Cast<byte, uint>(list).ToArray() : null;
        foreach (var target in new[] { _utf8String, _utf8Mime, _textMime, AtomString })
        {
            if (offered != null && !offered.Contains(target)) continue;
            if (ReadAs(target) is not { } bytes) continue;
            try { return StrictUtf8.GetString(bytes); }
            catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); } // STRING is Latin-1
            finally { Array.Clear(bytes); }
        }
        return null;
    }

    /// <summary>The clipboard in one format, or null when its owner does not offer that.</summary>
    private byte[]? ReadAs(uint target)
    {
        xcb_delete_property(_c, _window, _property);
        xcb_convert_selection(_c, _window, _clipboard, target, _property, CurrentTime);
        xcb_flush(_c);
        var answer = WaitFor(e => (e[0] & 0x7f) == SelectionNotify && U32(e, 12) == _clipboard, TimeSpan.FromSeconds(3));
        if (answer == null) throw new ClipboardUnavailableException("the program that owns the clipboard did not answer");
        if (U32(answer, 20) == None) return null;

        var reply = xcb_get_property_reply(_c, xcb_get_property(_c, 1, _window, _property, 0, 0, int.MaxValue / 4), IntPtr.Zero);
        if (reply == IntPtr.Zero) return null;
        try
        {
            if ((uint)Marshal.ReadInt32(reply, 8) == _incr)
                throw new ClipboardUnavailableException("its content is too large for a secret");
            var bytes = new byte[Marshal.ReadInt32(reply, 16) * (Marshal.ReadByte(reply, 1) / 8)];
            Marshal.Copy(reply + 32, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            free(reply);
        }
    }

    // ---- plumbing ----

    /// <summary>The X server's clock, read the way ICCCM asks: from the event of an empty property append.</summary>
    private uint ServerTime()
    {
        const byte append = 2;
        xcb_change_property(_c, append, _window, _timestamp, AtomInteger, 32, 0, []);
        xcb_flush(_c);
        var e = WaitFor(e => (e[0] & 0x7f) == PropertyNotify && U32(e, 8) == _timestamp, TimeSpan.FromSeconds(3))
            ?? throw new InvalidOperationException("the X server did not answer");
        return U32(e, 12);
    }

    private byte[]? WaitFor(Func<byte[], bool> match, TimeSpan max)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            while (NextEvent() is { } e)
            {
                if (match(e)) return e;
                Handle(e);
            }
            var left = max - watch.Elapsed;
            if (left <= TimeSpan.Zero) return null;
            WaitReadable(left);
        }
    }

    private byte[]? NextEvent()
    {
        var p = xcb_poll_for_event(_c);
        if (p == IntPtr.Zero)
        {
            if (xcb_connection_has_error(_c) != 0) throw new InvalidOperationException("the X11 connection was lost");
            return null;
        }
        var e = new byte[32];
        Marshal.Copy(p, e, 0, e.Length);
        free(p);
        return e;
    }

    private void WaitReadable(TimeSpan max)
    {
        const short pollIn = 1;
        var fd = new PollFd { Fd = xcb_get_file_descriptor(_c), Events = pollIn };
        poll(ref fd, 1, Math.Max(1, (int)max.TotalMilliseconds));
    }

    private uint Owner()
    {
        var reply = xcb_get_selection_owner_reply(_c, xcb_get_selection_owner(_c, _clipboard), IntPtr.Zero);
        if (reply == IntPtr.Zero) throw new InvalidOperationException("the X11 connection was lost");
        var owner = (uint)Marshal.ReadInt32(reply, 8);
        free(reply);
        return owner;
    }

    private uint Atom(string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name);
        var reply = xcb_intern_atom_reply(_c, xcb_intern_atom(_c, 0, (ushort)bytes.Length, bytes), IntPtr.Zero);
        if (reply == IntPtr.Zero) throw new InvalidOperationException("the X11 connection was lost");
        var atom = (uint)Marshal.ReadInt32(reply, 8);
        free(reply);
        return atom;
    }

    /// <summary>The window id stored in a property, or None.</summary>
    private uint WindowProperty(uint window, uint property)
    {
        const uint atomWindow = 33;
        var reply = xcb_get_property_reply(_c, xcb_get_property(_c, 0, window, property, atomWindow, 0, 1), IntPtr.Zero);
        if (reply == IntPtr.Zero) return None;
        var value = Marshal.ReadInt32(reply, 16) == 1 ? (uint)Marshal.ReadInt32(reply, 32) : None;
        free(reply);
        return value;
    }

    // X11 events and replies are in the client's byte order.
    private static uint U32(byte[] e, int offset) => BitConverter.ToUInt32(e, offset);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenIterator
    {
        public IntPtr Data;
        public int Remaining;
        public int Index;
    }

    private const string Xcb = "libxcb.so.1";

    // Requests return a cookie, a struct holding one uint; the replies take it back by value.
    [DllImport(Xcb)] private static extern IntPtr xcb_connect(string? display, out int screen);
    [DllImport(Xcb)] private static extern int xcb_connection_has_error(IntPtr c);
    [DllImport(Xcb)] private static extern void xcb_disconnect(IntPtr c);
    [DllImport(Xcb)] private static extern IntPtr xcb_get_setup(IntPtr c);
    [DllImport(Xcb)] private static extern ScreenIterator xcb_setup_roots_iterator(IntPtr setup);
    [DllImport(Xcb)] private static extern uint xcb_generate_id(IntPtr c);
    [DllImport(Xcb)] private static extern int xcb_flush(IntPtr c);
    [DllImport(Xcb)] private static extern int xcb_get_file_descriptor(IntPtr c);
    [DllImport(Xcb)] private static extern IntPtr xcb_poll_for_event(IntPtr c);
    [DllImport(Xcb)] private static extern uint xcb_create_window(IntPtr c, byte depth, uint window, uint parent,
        short x, short y, ushort width, ushort height, ushort border, ushort windowClass, uint visual, uint mask, uint[] values);
    [DllImport(Xcb)] private static extern uint xcb_intern_atom(IntPtr c, byte onlyIfExists, ushort length, byte[] name);
    [DllImport(Xcb)] private static extern IntPtr xcb_intern_atom_reply(IntPtr c, uint cookie, IntPtr error);
    [DllImport(Xcb)] private static extern uint xcb_change_property(IntPtr c, byte mode, uint window, uint property,
        uint type, byte format, uint length, byte[] data);
    [DllImport(Xcb)] private static extern uint xcb_delete_property(IntPtr c, uint window, uint property);
    [DllImport(Xcb)] private static extern uint xcb_get_property(IntPtr c, byte delete, uint window, uint property,
        uint type, uint offset, uint length);
    [DllImport(Xcb)] private static extern IntPtr xcb_get_property_reply(IntPtr c, uint cookie, IntPtr error);
    [DllImport(Xcb)] private static extern uint xcb_set_selection_owner(IntPtr c, uint owner, uint selection, uint time);
    [DllImport(Xcb)] private static extern uint xcb_get_selection_owner(IntPtr c, uint selection);
    [DllImport(Xcb)] private static extern IntPtr xcb_get_selection_owner_reply(IntPtr c, uint cookie, IntPtr error);
    [DllImport(Xcb)] private static extern uint xcb_convert_selection(IntPtr c, uint requestor, uint selection,
        uint target, uint property, uint time);
    [DllImport(Xcb)] private static extern uint xcb_send_event(IntPtr c, byte propagate, uint destination, uint mask, byte[] e);
    [DllImport("libc")] private static extern int poll(ref PollFd fds, nuint count, int timeout);
    [DllImport("libc")] private static extern void free(IntPtr p);
}
