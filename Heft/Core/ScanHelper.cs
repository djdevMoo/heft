using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;

namespace Heft.Core;

public sealed class ElevationDeclinedException : Exception;

/// <summary>
/// The only part that runs as administrator: a second, windowless copy of Heft that can do exactly one thing,
/// read a drive's file table and send the list back. It closes when the window does.
/// </summary>
public static class ScanHelper
{
    public const string Arg = "--scan-helper";

    public static int Run(string pipeName)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            pipe.Connect(10_000);
            for (int letter; (letter = pipe.ReadByte()) != -1;)
            {
                if (!char.IsAsciiLetterUpper((char)letter)) return 2;
                try
                {
                    int last = -1; var gate = new object();
                    var ix = MftScanner.Scan($@"{(char)letter}:\", pct =>
                    {
                        lock (gate) { if (pct <= last || pct > 100) return; last = pct; pipe.WriteByte((byte)'P'); pipe.WriteByte((byte)pct); }
                    });
                    pipe.WriteByte((byte)'D'); ix.Write(pipe);
                }
                catch (Exception e) when (pipe.IsConnected)
                {
                    pipe.WriteByte((byte)'E');
                    using var w = new BinaryWriter(pipe, System.Text.Encoding.UTF8, true); w.Write(e.Message);
                }
                pipe.Flush();
                GC.Collect(2, GCCollectionMode.Aggressive);
            }
            return 0;
        }
        catch (Exception e) when (e is IOException or TimeoutException) { return 1; } // the window went away
    }
}

/// <summary>Window side. Starts the helper once, so rescans don't ask for permission again.</summary>
public sealed class ScanClient : IDisposable
{
    NamedPipeServerStream? pipe;

    public async Task<FileIndex> ScanAsync(string root, Action<int> progress, CancellationToken ct)
    {
        if (pipe is not { IsConnected: true }) await StartAsync(ct);
        var p = pipe!;
        using var _ = ct.Register(Dispose);
        try
        {
            return await Task.Run(() =>
            {
                p.WriteByte((byte)char.ToUpperInvariant(root[0]));
                while (true)
                    switch (p.ReadByte())
                    {
                        case 'P': progress(p.ReadByte()); break;
                        case 'D': return FileIndex.Read(p);
                        case 'E': using (var r = new BinaryReader(p, System.Text.Encoding.UTF8, true)) throw new IOException(r.ReadString());
                        default: throw new IOException("The scanner stopped unexpectedly.");
                    }
            });
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { throw new IOException("The scanner stopped unexpectedly.", e); }
    }

    async Task StartAsync(CancellationToken ct)
    {
        Dispose();
        var name = "heft-" + Guid.NewGuid().ToString("N");
        pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 1 << 20, 1 << 20);
        try
        {
            using var helper = await Task.Run(() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{ScanHelper.Arg} {name}") { Verb = "runas", UseShellExecute = true }));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter(15_000);
            await pipe.WaitForConnectionAsync(stop.Token);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { Dispose(); throw new ElevationDeclinedException(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { Dispose(); throw new IOException("The scanner didn't start."); }
        catch (Win32Exception e) { Dispose(); throw new IOException(e.Message, e); }
    }

    public void Dispose() { pipe?.Dispose(); pipe = null; }
}
