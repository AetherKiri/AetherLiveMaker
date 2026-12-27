using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using LiveMaker.Core;
using FFmpeg.AutoGen;
using LiveMaker.Core.Vm;
using LiveMaker.Core.Formats.Lsb;
using LiveMaker.Media.Video;

namespace AetherLiveMaker;

internal static unsafe class NativeExports
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Host
    {
        public nint Context;
        public delegate* unmanaged[Cdecl]<nint, int, byte*, void> Log;
        public delegate* unmanaged[Cdecl]<byte*, nint> MediaSymbol;
        public delegate* unmanaged[Cdecl]<byte*, nuint, byte*, int> Sha256;

        public readonly void Report(int level, string message)
        {
            if (Log == null) return;
            fixed (byte* utf8 = Encoding.UTF8.GetBytes(message + '\0')) Log(Context, level, utf8);
        }
    }

    private static delegate* unmanaged[Cdecl]<byte*, nuint, byte*, int> nativeHash;
    private static byte[] Hash(ReadOnlySpan<byte> bytes)
    {
        byte[] digest = new byte[32];
        fixed (byte* src = bytes)
        fixed (byte* dst = digest)
            if (nativeHash(src, (nuint)bytes.Length, dst) == 0) throw new InvalidOperationException("SHA-256 failed.");
        return digest;
    }

    private sealed class MediaResolver(Host host) : IFunctionResolver
    {
        public T GetFunctionDelegate<T>(string libraryName, string functionName, bool throwOnError = true)
        {
            fixed (byte* name = Encoding.ASCII.GetBytes(functionName + '\0'))
            {
                nint address = host.MediaSymbol(name);
                if (address == 0) throw new EntryPointNotFoundException(functionName);
                return Marshal.GetDelegateForFunctionPointer<T>(address);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Frame
    {
        public uint Width, Height;
        public ulong Serial;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Edit
    {
        public int X, Y, Start, End;
        public uint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Api
    {
        public delegate* unmanaged[Cdecl]<Host*, byte*, byte*, int, Frame*, nint> Open;
        public delegate* unmanaged[Cdecl]<nint, void> Close;
        public delegate* unmanaged[Cdecl]<nint, uint, Frame*, int> Tick;
        public delegate* unmanaged[Cdecl]<nint, int, int, float, float, float, int> Event;
        public delegate* unmanaged[Cdecl]<nint, byte*, nuint, int> Read;
        public delegate* unmanaged[Cdecl]<nint, float*, int, void> Mix;
        public delegate* unmanaged[Cdecl]<nint, Edit*, byte*, uint, int> EditState;
    }

    [UnmanagedCallersOnly(EntryPoint = "aether_livemaker_get_api", CallConvs = [typeof(CallConvCdecl)])]
    public static int GetApi(Api* table, nuint size)
    {
        if (table == null || size != (nuint)sizeof(Api)) return 0;
        *table = new() { Open = &Open, Close = &Close, Tick = &Tick, Event = &Event, Read = &Read, Mix = &Mix, EditState = &EditState };
        return 1;
    }

    private sealed record Session(GameSession Game, Host Host)
    {
        public int Fail(Exception e) { Host.Report(4, e.Message); return -1; }
    }

    private static Session Get(nint instance) => (Session)GCHandle.FromIntPtr(instance).Target!;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint Open(Host* host, byte* root, byte* writable, int virtualAudio, Frame* frame)
    {
        var callbacks = *host;
        try
        {
            void Warn(string message) => callbacks.Report(3, message);
            if (callbacks.Sha256 != null)
            {
                nativeHash = callbacks.Sha256;
                ContentHash.Override = Hash;
            }
            var backend = new FfmpegBackend(new MediaResolver(callbacks), Warn);
            string directory = Marshal.PtrToStringUTF8((nint)root)!;
            // Match GameSaveLocations.resolve, including the spelling of decomposed names on macOS.
            string path = Path.GetFullPath(directory).Replace('\\', '/').TrimEnd('/');
            string key = Convert.ToHexStringLower(ContentHash.Sha256(Encoding.UTF8.GetBytes(path)))[..20];
            string storage = Path.Combine(Marshal.PtrToStringUTF8((nint)writable)!, "livemaker", "saves", key);
            var game = new GameSession(directory, storage, backend, virtualAudio != 0, Warn);
            *frame = new() { Width = (uint)game.Frame.Width, Height = (uint)game.Frame.Height, Serial = game.Sequence };
            return GCHandle.ToIntPtr(GCHandle.Alloc(new Session(game, callbacks)));
        }
        catch (Exception e) { callbacks.Report(4, e.Message); return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Close(nint instance)
    {
        var session = Get(instance);
        try { session.Game.Dispose(); }
        catch (Exception e) { session.Fail(e); }
        finally { GCHandle.FromIntPtr(instance).Free(); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Tick(nint instance, uint milliseconds, Frame* frame)
    {
        var session = Get(instance);
        try
        {
            session.Game.Tick(milliseconds);
            frame->Serial = session.Game.Sequence;
            // Completed means that the page script returned. Live objects
            // continue receiving callbacks until an explicit Terminate.
            return session.Game.Vm.State == VmState.Terminated ? 1 : 0;
        }
        catch (Exception e) { return session.Fail(e); }
    }

    private enum Input { Move, Down, Up, Scroll, KeyDown, KeyUp, Text, Suspend }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Event(nint instance, int kind, int value, float x, float y, float wheel)
    {
        var session = Get(instance);
        try
        {
            var game = session.Game;
            switch ((Input)kind)
            {
                case Input.Move: case Input.Scroll: game.Pointer(x, y, -1, false, wheel); break;
                case Input.Down: case Input.Up: game.Pointer(x, y, value, kind == (int)Input.Down, 0); break;
                case Input.KeyDown: case Input.KeyUp: game.Key(value, kind == (int)Input.KeyDown); break;
                case Input.Text: game.Text(value); break;
                case Input.Suspend: game.Suspend(); break;
                default: return -1;
            }
            return 0;
        }
        catch (Exception e) { return session.Fail(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Read(nint instance, byte* output, nuint capacity)
    {
        var session = Get(instance);
        try
        {
            var pixels = session.Game.Frame.Pixels;
            if (output == null || capacity < (nuint)pixels.Length) return -1;
            pixels.CopyTo(new Span<byte>(output, pixels.Length));
            return 0;
        }
        catch (Exception e) { return session.Fail(e); }
    }

    private static int ScalarOffset(string text, int index)
    {
        int count = 0;
        foreach (var rune in text.AsSpan(0, Math.Clamp(index, 0, text.Length)).EnumerateRunes()) count++;
        return count;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int EditState(nint instance, Edit* state, byte* output, uint capacity)
    {
        var session = Get(instance);
        try
        {
            var game = session.Game;
            *state = default;
            if (game.Vm.FocusedControl is not { Kind: SceneObjectKind.Edit or SceneObjectKind.Memo } edit ||
                edit.Get(PropertyType.PR_READONLY).AsBool() || game.Presenter.EditCaret is not { } caret) return 0;
            var text = edit.Get(PropertyType.PR_TEXT).AsString();
            var selection = edit.Control.Edit;
            state->X = (int)caret.Position.X;
            state->Y = (int)(caret.Position.Y + caret.Height);
            state->Start = ScalarOffset(text, selection.SelectionStart);
            state->End = ScalarOffset(text, selection.SelectionStart + selection.SelectionLength);
            state->Length = (uint)Encoding.UTF8.GetByteCount(text);
            if (output != null)
            {
                if (capacity <= state->Length) return -1;
                Encoding.UTF8.GetBytes(text, new Span<byte>(output, (int)state->Length));
                output[state->Length] = 0;
            }
            return 1;
        }
        catch (Exception e) { return session.Fail(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Mix(nint instance, float* output, int count)
    {
        var samples = new Span<float>(output, count);
        try { Get(instance).Game.Mixer.Render(samples); }
        catch { samples.Clear(); }
    }
}
