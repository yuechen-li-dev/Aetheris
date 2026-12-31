using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Aetheris.CLI;

public enum CadAssistantInspectionStatus
{
    Unavailable,
    LaunchFailed,
    ImportFailed,
    TimedOut,
    Displayed,
    DisplayedWithWarnings,
    InspectionCompleted,
}

public sealed record CadAssistantInspectionOptions(string? ExecutablePath, TimeSpan Timeout, string EvidenceDirectory);

public sealed record CadAssistantInspectionResult(
    CadAssistantInspectionStatus Status,
    string? ResolvedExecutablePath,
    string ArtifactPath,
    string ArtifactSha256,
    IReadOnlyList<string> LaunchArguments,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    int? ImportProgress,
    string? DisplayStatus,
    bool WindowResponsive,
    long StableForMilliseconds,
    IReadOnlyList<string> Screenshots,
    IReadOnlyList<string> Diagnostics);

/// <summary>
/// Bounded external-display harness. CAD Assistant has no stable public import
/// completion API, so the harness records the raw process/window observations
/// and refuses to infer visual geometry correctness from them.
/// </summary>
public static class CadAssistantInspection
{
    public static CadAssistantInspectionResult Inspect(string stepPath, CadAssistantInspectionOptions options)
    {
        var artifactPath = Path.GetFullPath(stepPath);
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(artifactPath))).ToLowerInvariant();
        var started = DateTimeOffset.UtcNow;
        var executable = ResolveExecutable(options.ExecutablePath);
        if (executable is null)
            return Result(CadAssistantInspectionStatus.Unavailable, null, artifactPath, hash, started, null, false, 0, [], ["CAD Assistant was not found. Set --cad-assistant-path or AETHERIS_CAD_ASSISTANT_PATH."]);

        Directory.CreateDirectory(options.EvidenceDirectory);
        using var process = new Process { StartInfo = new ProcessStartInfo(executable, Quote(artifactPath)) { UseShellExecute = true } };
        try
        {
            if (!process.Start())
                return Result(CadAssistantInspectionStatus.LaunchFailed, executable, artifactPath, hash, started, null, false, 0, [], ["Process.Start returned false."]);
        }
        catch (Exception ex)
        {
            return Result(CadAssistantInspectionStatus.LaunchFailed, executable, artifactPath, hash, started, null, false, 0, [], [ex.Message]);
        }

        var deadline = DateTimeOffset.UtcNow + options.Timeout;
        var stableSince = DateTimeOffset.UtcNow;
        IntPtr lastWindow = IntPtr.Zero;
        while (DateTimeOffset.UtcNow < deadline)
        {
            process.Refresh();
            if (process.HasExited)
                return Result(CadAssistantInspectionStatus.ImportFailed, executable, artifactPath, hash, started, process, false, 0, [], [$"CAD Assistant exited with code {process.ExitCode} before a display-ready window was observed."]);
            var handle = process.MainWindowHandle;
            if (handle != IntPtr.Zero && process.Responding)
            {
                if (handle != lastWindow) { lastWindow = handle; stableSince = DateTimeOffset.UtcNow; }
                var stable = DateTimeOffset.UtcNow - stableSince;
                if (stable >= TimeSpan.FromSeconds(2))
                {
                    var screenshots = CaptureEvidence(handle, options.EvidenceDirectory);
                    var notes = screenshots.Count == 2
                        ? new[] { "A responsive CAD Assistant window remained stable for two seconds. Import-progress and display-status controls are not exposed through a stable automation API, so this is a display observation with warnings, not a visual geometry pass." }
                        : new[] { "A responsive CAD Assistant window was observed, but native screenshot capture failed. This is not a clean display admission." };
                    TryCloseOwnedProcess(process);
                    return Result(screenshots.Count == 2 ? CadAssistantInspectionStatus.DisplayedWithWarnings : CadAssistantInspectionStatus.DisplayedWithWarnings, executable, artifactPath, hash, started, process, true, (long)stable.TotalMilliseconds, screenshots, notes);
                }
            }
            Thread.Sleep(100);
        }
        TryCloseOwnedProcess(process);
        return Result(CadAssistantInspectionStatus.TimedOut, executable, artifactPath, hash, started, process, false, 0, [], $"No stable responsive CAD Assistant window was observed within {options.Timeout}.");
    }

    public static string? ResolveExecutable(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return File.Exists(explicitPath) ? explicitPath : null;
        }
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("AETHERIS_CAD_ASSISTANT_PATH"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CAD Assistant", "CAD Assistant.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "CAD Assistant", "CAD Assistant.exe"),
        };
        return candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));
    }

    private static CadAssistantInspectionResult Result(CadAssistantInspectionStatus status, string? executable, string artifact, string hash, DateTimeOffset started, Process? process, bool responsive, long stable, IReadOnlyList<string> screenshots, params string[] diagnostics)
        => new(status, executable, artifact, hash, executable is null ? [] : [artifact], started, DateTimeOffset.UtcNow, null, null, responsive, stable, screenshots, diagnostics);

    private static string Quote(string value) => $"\"{value.Replace("\"", "\\\"")}\"";

    private static void TryCloseOwnedProcess(Process process)
    {
        try { if (!process.HasExited && process.MainWindowHandle != IntPtr.Zero) process.CloseMainWindow(); }
        catch { /* best-effort only; never touch a process the harness did not start. */ }
    }

    private static IReadOnlyList<string> CaptureEvidence(IntPtr window, string evidenceDirectory)
    {
        // Native capture avoids taking a dependency on System.Drawing in the cross-platform CLI.
        // A second capture is a bounded secondary observation; no input is synthesized because
        // CAD Assistant does not offer a stable public camera automation contract.
        var first = Path.Combine(evidenceDirectory, "cad-assistant-isometric.png");
        var second = Path.Combine(evidenceDirectory, "cad-assistant-secondary.png");
        return CaptureWindowPng(window, first) && CaptureWindowPng(window, second) ? [first, second] : [];
    }

    private static bool CaptureWindowPng(IntPtr window, string destination)
    {
        if (!OperatingSystem.IsWindows() || !GetWindowRect(window, out var rect)) return false;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return false;
        var source = GetWindowDC(window);
        var memory = CreateCompatibleDC(source);
        var bitmap = CreateCompatibleBitmap(source, width, height);
        var previous = IntPtr.Zero;
        try
        {
            if (source == IntPtr.Zero || memory == IntPtr.Zero || bitmap == IntPtr.Zero) return false;
            previous = SelectObject(memory, bitmap);
            if (!BitBlt(memory, 0, 0, width, height, source, 0, 0, 0x00CC0020)) return false;
            var info = new BitmapInfo { Header = new BitmapInfoHeader { Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32, Compression = 0 } };
            var stride = width * 4;
            var pixels = new byte[stride * height];
            if (GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, 0) == 0) return false;
            using var output = File.Create(destination);
            BgraPng.Write(output, width, height, pixels, stride);
            return true;
        }
        catch { return false; }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            if (source != IntPtr.Zero) ReleaseDC(window, source);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfoHeader { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public BitmapInfoHeader Header; public uint Colors; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hDc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDc, IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint rasterOperation);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hDc, IntPtr bitmap, uint startScan, uint scanLines, byte[] bits, ref BitmapInfo info, uint usage);
}
