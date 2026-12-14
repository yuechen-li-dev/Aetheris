using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Aetheris.Kernel.Core.Geometry.Curves;

namespace Aetheris.FreeCad;

/// <summary>Serial, disposable FreeCAD session for offline comparisons. No native dependency in the kernel.</summary>
public sealed class FreeCadClient : IDisposable
{
    private readonly Process worker;
    private bool disposed;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Queue<string> errors = new();

    public FreeCadClient(string? python = null)
    {
        python ??= Environment.GetEnvironmentVariable("AETHERIS_FREECAD_PYTHON");
        if (string.IsNullOrWhiteSpace(python) && OperatingSystem.IsWindows())
            python = Directory.EnumerateDirectories(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FreeCAD*")
                .OrderDescending().Select(dir => Path.Combine(dir, "bin", "python.exe")).FirstOrDefault(File.Exists);
        if (string.IsNullOrWhiteSpace(python))
            throw new FileNotFoundException("Set AETHERIS_FREECAD_PYTHON to a Python executable with FreeCAD and Part.");
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "-I", "-u", Path.Combine(AppContext.BaseDirectory, "worker.py") }
        };
        worker = Process.Start(start) ?? throw new IOException("Cannot start FreeCAD Python.");
        worker.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not { } message) return;
            lock (errors)
            {
                if (errors.Count == 10) errors.Dequeue();
                errors.Enqueue(message);
            }
        };
        worker.BeginErrorReadLine();
    }

    public Task<JsonElement> InspectStepAsync(string path, CancellationToken cancellation = default) =>
        QueryAsync(new { op = "inspect", a = new { kind = "step", path = Path.GetFullPath(path) } }, cancellation);

    /// <summary>Transfer the actual polynomial spline, without fitting a polyline in OCCT.</summary>
    public static object Spline(BSpline3Curve curve) => new
    {
        kind = "spline", degree = curve.Degree, knots = curve.KnotValues, multiplicities = curve.KnotMultiplicities,
        poles = curve.ControlPoints.Select(p => new[] { p.X, p.Y, p.Z })
    };

    public async Task<JsonElement> QueryAsync(object request, CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var line = JsonSerializer.Serialize(request);
        await gate.WaitAsync(cancellation);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            string? reply;
            try
            {
                await worker.StandardInput.WriteLineAsync(line.AsMemory(), timeout.Token);
                reply = await worker.StandardOutput.ReadLineAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                // An unread reply would desynchronize all later requests.
                if (!worker.HasExited) worker.Kill();
                if (cancellation.IsCancellationRequested) throw;
                throw new TimeoutException("FreeCAD did not respond within two minutes. Start a new session.");
            }
            if (reply is null)
            {
                lock (errors) throw new IOException("FreeCAD stopped before replying. " + string.Join(Environment.NewLine, errors));
            }
            var envelope = JsonSerializer.Deserialize<JsonElement>(reply);
            if (envelope.TryGetProperty("error", out var error)) throw new InvalidDataException(error.GetString());
            return envelope.GetProperty("result");
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            if (!worker.HasExited)
            {
                worker.StandardInput.Close();
                if (!worker.WaitForExit(2000)) worker.Kill();
            }
        }
        finally { worker.Dispose(); gate.Dispose(); }
    }
}
