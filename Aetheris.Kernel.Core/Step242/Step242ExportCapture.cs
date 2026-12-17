using Aetheris.Kernel.Core.Brep;

namespace Aetheris.Kernel.Core.Step242;

/// <summary>One successful body export: its inputs and the text it produced.</summary>
internal sealed record Step242ExportCall(BrepBody Body, IReadOnlyList<Step242SemanticPmi>? SemanticPmi, Step242ExportOptions? Options, string Text);

/// <summary>
/// Records the inputs of every successful <see cref="Step242Exporter"/> body export
/// made inside a scope on the current async flow. A saved B-rep layer keeps the
/// call whose text is the STEP a build wrote, so the same file can be written
/// again from the stored body.
/// </summary>
internal static class Step242ExportCapture
{
    private static readonly AsyncLocal<List<Step242ExportCall>?> Calls = new();

    public static Scope Begin() => new(Calls.Value, Calls.Value = []);

    // Builds may export from parallel work items that share the scope's list.
    public static void Record(BrepBody body, IReadOnlyList<Step242SemanticPmi>? semanticPmi, Step242ExportOptions? options, string text)
    {
        if (Calls.Value is not { } calls) return;
        lock (calls) calls.Add(new Step242ExportCall(body, semanticPmi, options, text));
    }

    internal sealed class Scope(List<Step242ExportCall>? outer, List<Step242ExportCall> calls) : IDisposable
    {
        public IReadOnlyList<Step242ExportCall> Calls { get { lock (calls) return calls.ToArray(); } }
        public void Dispose() => Step242ExportCapture.Calls.Value = outer;
    }
}
