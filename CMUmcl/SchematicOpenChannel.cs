// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Windows.Threading;
using CMUmcl.Content;
using CMUmcl.Update;
using Microsoft.Win32.SafeHandles;

namespace CMUmcl;

// Only the owner of the existing installation lock listens. The updater never does.
internal sealed class SchematicOpenChannel : IDisposable
{
    private const int TimeoutMs = 2000;
    private const int MaxChars = 32767;
    private readonly CancellationTokenSource _stop = new();

    private static string PipeName()
    {
        using var process = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        string install = UpdateProtocol.InstallLockName(AppContext.BaseDirectory).Replace('\\', '.');
        return $"{install}.Open.{process.SessionId}.{identity.User.Value}";
    }

    internal SchematicOpenChannel(Action<string?> receive)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var access = new PipeSecurity();
        access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        access.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        _ = ListenAsync(PipeName(), access, Dispatcher.CurrentDispatcher, receive, _stop.Token);
    }

    private static async Task ListenAsync(string name, PipeSecurity access, Dispatcher dispatcher,
        Action<string?> receive, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 2, PipeTransmissionMode.Message,
                    PipeOptions.Asynchronous, MaxChars * 2, 1, access);
                using var shutdown = stop.Register(pipe.Dispose);
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                using var timeout = new CancellationTokenSource(TimeoutMs);
                using var abort = timeout.Token.Register(pipe.Dispose);
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid) || !SameLauncher(pid)) continue;

                // One message: a single zero byte activates the launcher, otherwise a UTF-16 path.
                byte[] data = new byte[MaxChars * 2];
                int count = await pipe.ReadAsync(data, 0, data.Length).ConfigureAwait(false);
                if (count == 0 || !pipe.IsMessageComplete || dispatcher.HasShutdownStarted) continue;
                string? path = null;
                if (count != 1 || data[0] != 0)
                {
                    if (count % 2 != 0) continue;
                    path = Encoding.Unicode.GetString(data, 0, count);
                    if (!SchematicFile.IsSupportedPath(path)) continue;
                }
                _ = dispatcher.BeginInvoke(new Action(() => { if (!stop.IsCancellationRequested) receive(path); }));
                await pipe.WriteAsync(new byte[] { 1 }, 0, 1).ConfigureAwait(false);
            }
            catch (Exception ex) when (ChannelError(ex))
            {
                // A disconnected sender must not prevent the next open request.
                if (!stop.IsCancellationRequested) await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    internal static bool TrySend(string? path)
    {
        if (path != null && (path.Length > MaxChars || !SchematicFile.IsSupportedPath(path))) return false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            pipe.Connect(TimeoutMs);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int pid) || !SameLauncher(pid)) return false;
            AllowSetForegroundWindow(pid);
            byte[] data = path == null ? new byte[1] : Encoding.Unicode.GetBytes(path);
            byte[] ack = new byte[1];
            var reply = pipe.ReadAsync(ack, 0, 1);
            var write = pipe.WriteAsync(data, 0, data.Length);
            return Task.WaitAll(new[] { write, reply }, TimeoutMs) && reply.Result == 1 && ack[0] == 1;
        }
        catch (Exception ex) when (ChannelError(ex) || ex is TimeoutException or AggregateException) { return false; }
    }

    private static bool SameLauncher(int pid)
    {
        using var here = Process.GetCurrentProcess();
        using var peer = Process.GetProcessById(pid);
        return peer.SessionId == here.SessionId &&
            string.Equals(peer.MainModule.FileName, here.MainModule.FileName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ChannelError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or Win32Exception or OperationCanceledException;

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _stop.Dispose();
    }

    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
}
