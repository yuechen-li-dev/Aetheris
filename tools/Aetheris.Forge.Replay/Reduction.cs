using System.Text.Json.Nodes;
using Aetheris.Forge.Host;

namespace Aetheris.Forge.Replay;

internal static class Reduction
{
    // Preserve the exact failed result, including the template version and every diagnostic.
    // Remove prerequisite calls first, then delete fields and array entries to a fixed point.
    internal static ForgeTrace? Minimize(ForgeTrace trace)
    {
        var budget = 128;
        bool Matches(ForgeTrace candidate)
        {
            if (--budget < 0) return false;
            try { Replay.Run(candidate, new ForgeProtocolHost()); return true; }
            catch (Replay.Mismatch) { return false; }
        }

        var last = trace.Calls[^1];
        if (last.Tool != "forge_invoke" || last.Expect["build"]?["success"]?.GetValue<bool>() != false)
            throw new InvalidDataException("The last call must be a refused Forge build.");
        var best = trace with { Calls = [last with { Slot = 1 }] };
        if (!Matches(best))
        {
            if (!Matches(trace)) return null;
            best = trace;
        }
        while (budget > 0)
        {
            var smaller = Candidates(best).Take(budget).FirstOrDefault(Matches);
            if (smaller is null) break;
            best = smaller;
        }
        if (budget == 0) Console.Error.WriteLine("Reduction reached 128 trials. Further deletions may be possible.");
        return best;
    }

    private static IEnumerable<ForgeTrace> Candidates(ForgeTrace current)
    {
        for (var i = 0; i < current.Calls.Length - 1; i++)
            yield return current with { Calls = current.Calls.Where((_, index) => index != i).ToArray() };
        var last = current.Calls[^1];
        foreach (var input in Deletions(last.Input))
        {
            if (input["template"] is null) continue;
            yield return current with { Calls = [.. current.Calls[..^1], last with { Input = input.AsObject() }] };
        }
    }

    private static IEnumerable<JsonNode> Deletions(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                var copy = obj.DeepClone().AsObject();
                copy.Remove(key);
                yield return copy;
                if (value is null) continue;
                foreach (var child in Deletions(value))
                {
                    copy = obj.DeepClone().AsObject();
                    copy[key] = child;
                    yield return copy;
                }
            }
        }
        if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                var copy = array.DeepClone().AsArray();
                copy.RemoveAt(i);
                yield return copy;
            }
        }
    }
}
