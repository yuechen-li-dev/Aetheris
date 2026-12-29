using System.Text.Json;
using Aetheris.Forge.Host;

namespace Aetheris.Forge.Replay;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args is ["record", var dir])
            {
                var recorder = new Recorder(dir, Environment.CurrentDirectory);
                var captureFailed = false;
                var status = ForgeMcpServer.Run(Console.In, Console.Out, Environment.CurrentDirectory, (line, response) =>
                {
                    try { recorder.Observe(line, response); }
                    catch (Exception error) when (IsSessionError(error))
                    {
                        captureFailed = true;
                        Console.Error.WriteLine($"Forge capture failed. {error.Message}");
                    }
                });
                return captureFailed ? 1 : status;
            }
            if (args is ["replay", var path])
            {
                var trace = ForgeTrace.Load(path);
                Replay.Verify(trace);
                var count = trace.Calls.Length == 1 ? "1 call" : $"{trace.Calls.Length} calls";
                Console.WriteLine($"Verified {count} twice fresh and once warm. Recorded: {trace.Revision}. Current: {new ForgeProtocolHost().GetHostInfo().AetherisVersion}.");
                return 0;
            }
            Console.Error.WriteLine("Usage: Aetheris.Forge.Replay record <new-directory> | replay <session.json>");
            return 2;
        }
        catch (Exception error) when (IsSessionError(error))
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static bool IsSessionError(Exception error) => error is IOException or UnauthorizedAccessException
        or JsonException or InvalidDataException or ArgumentException or InvalidOperationException or Replay.Mismatch;
}
