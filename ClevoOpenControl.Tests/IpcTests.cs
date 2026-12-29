// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

/// <summary>
/// Exercises the IPC client timeout path against an in-process pipe server that accepts the
/// handshake and then deliberately withholds a response. No hardware or core process runs.
/// </summary>
internal static class IpcTests
{
    internal static void Run()
    {
        const string token = "ipc-test-token-0123456789abcdef";
        string pipeName = "ClevoOpenControl.IpcTimeout." + Environment.ProcessId + "." +
                          Guid.NewGuid().ToString("N")[..8];
        using var release = new ManualResetEventSlim(false);
        var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var thread = new Thread(() =>
        {
            try
            {
                server.WaitForConnection();
                using var reader = new StreamReader(server, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), 4096, leaveOpen: true)
                {
                    AutoFlush = true,
                };
                string? hello = reader.ReadLine();
                if (hello is null || !hello.StartsWith("hello\t", StringComparison.Ordinal)) return;
                writer.Write("ok\t3\t1\t1.0\t1\n");
                string? request = reader.ReadLine();
                if (request is null) return;
                release.Wait(5000);
            }
            catch { }
        })
        {
            IsBackground = true,
            Name = "IpcTimeoutFakeServer",
        };
        thread.Start();
        try
        {
            if (!CoreServiceClient.ConnectExistingForTests(pipeName, token, Environment.ProcessPath ?? "test", 250))
                throw new Exception("IPC timeout client could not connect: " + CoreServiceClient.LastError);
            var watch = Stopwatch.StartNew();
            bool ok = CoreServiceClient.TryLoadSettings(out _, out _);
            watch.Stop();
            if (ok || watch.ElapsedMilliseconds > 3000 || CoreServiceClient.IsActive ||
                !(CoreServiceClient.LastError?.Contains("timed out", StringComparison.OrdinalIgnoreCase) ?? false))
                throw new Exception(
                    $"Stuck core request was not aborted (ok={ok}, elapsed={watch.ElapsedMilliseconds} ms, " +
                    $"active={CoreServiceClient.IsActive}, error={CoreServiceClient.LastError})");
        }
        finally
        {
            release.Set();
            try { server.Disconnect(); } catch { }
            try { server.Dispose(); } catch { }
            CoreServiceClient.ResetForTests();
            thread.Join(1000);
        }
        if (CoreServiceClient.IsActive || CoreServiceClient.RequestTimeoutMs != 10_000)
            throw new Exception("IPC test state was not reset");
    }
}
