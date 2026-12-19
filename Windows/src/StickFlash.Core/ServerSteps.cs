namespace StickFlash.Core;

/// <summary>Splits a stick's README into its numbered steps and the notes after them (Mac: ServerSteps.swift).</summary>
public static class ServerSteps
{
    public static (List<string> Steps, List<string> Notes) Parse(string text)
    {
        var steps = new List<string>();
        var notes = new List<string>();
        var ended = false;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0) { ended = steps.Count > 0; continue; }
            var dot = t.IndexOf('.');
            if (!ended && dot > 0 && int.TryParse(t[..dot], out _)) steps.Add(t[(dot + 1)..].Trim());
            else if (ended) notes.Add(t);
            else if (steps.Count > 0) steps[^1] += " " + t;
        }
        return (steps, notes);
    }
}
