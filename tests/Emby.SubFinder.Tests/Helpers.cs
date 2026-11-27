using System.Text;
using Emby.SubFinder.Core;
using MediaBrowser.Model.Logging;

namespace Emby.SubFinder.Tests;

/// <summary>A made-up film: cues at random times, "speech" under each from its start until 0.6 s before its end.</summary>
internal static class Film
{
    private static readonly string[] English =
    {
        "I don't know what you want from me.", "Where have you been all this time?", "We should have told them the truth.",
        "There is nothing more that we can do here.", "What do you think about it?", "He said that he would be back soon.",
        "I was there when it happened, and it was not good.", "They have been waiting for you all day.", "Can you tell me where she went?",
        "This is not the way that I wanted it to be.", "You were right about him from the start.", "Let me see what I can do for you."
    };

    private static readonly string[] French =
    {
        "Je ne sais pas ce que vous voulez de moi.", "Où étais-tu pendant tout ce temps ?", "Nous aurions dû leur dire la vérité.",
        "Il n'y a plus rien que nous puissions faire ici.", "Qu'est-ce que tu en penses ?", "Il a dit qu'il serait bientôt de retour.",
        "J'étais là quand c'est arrivé, et ce n'était pas bien.", "Ils vous ont attendu toute la journée.", "Elle est partie avec lui dans la nuit."
    };

    public static List<CueTime> Cues(int count, int seed, long startMs = 4000)
    {
        var rnd = new Random(seed);
        var cues = new List<CueTime>();
        var t = startMs;
        for (var i = 0; i < count; i++)
        {
            var length = rnd.Next(1200, 4500);
            cues.Add(new CueTime(t, t + length));
            t += length + rnd.Next(400, 7000);
        }
        return cues;
    }

    public static string Srt(IEnumerable<CueTime> cues, bool french = false)
    {
        var lines = french ? French : English;
        return string.Concat(cues.Select((c, i) => $"{i + 1}\r\n{SrtTimes.Format(c.StartMs)} --> {SrtTimes.Format(c.EndMs)}\r\n{lines[i % lines.Length]}\r\n\r\n"));
    }

    public static SpeechTrack Speech(IList<CueTime> cues, int seed = 1)
    {
        var rnd = new Random(seed);
        var frames = (int)(cues[^1].EndMs / SpeechTrack.FrameMs) + 500;
        var level = new float[frames];
        for (var i = 0; i < frames; i++) level[i] = 2f + (float)rnd.NextDouble() * 0.5f;
        foreach (var c in cues)
            for (var f = c.StartMs / SpeechTrack.FrameMs; f < (c.EndMs - 600) / SpeechTrack.FrameMs; f++)
                level[f] = 4.5f + (float)rnd.NextDouble();
        return SpeechTrack.FromEnergies(level);
    }

    public static List<CueTime> Moved(IEnumerable<CueTime> cues, long ms) => cues.Select(c => new CueTime(c.StartMs + ms, c.EndMs + ms)).ToList();

    public static List<CueTime> Stretched(IEnumerable<CueTime> cues) =>
        cues.Select(c => new CueTime((long)(c.StartMs * 25 / 23.976), (long)(c.EndMs * 25 / 23.976))).ToList();

    public static byte[] Bytes(string srt) => Encoding.UTF8.GetBytes(srt);
}

/// <summary>Keeps what was logged, for tests that check the log.</summary>
internal sealed class ListLogger : ILogger
{
    public List<string> Lines { get; } = new();

    private void Add(string level, string message, object[] args)
    {
        string text;
        try { text = args == null || args.Length == 0 ? message : string.Format(message, args); }
        catch (FormatException) { text = message; }
        lock (Lines) Lines.Add(level + " " + text);
    }

    public void Info(string message, params object[] paramList) => Add("Info", message, paramList);
    public void Error(string message, params object[] paramList) => Add("Error", message, paramList);
    public void Warn(string message, params object[] paramList) => Add("Warn", message, paramList);
    public void Debug(string message, params object[] paramList) => Add("Debug", message, paramList);
    public void Fatal(string message, params object[] paramList) => Add("Fatal", message, paramList);
    public void FatalException(string message, Exception exception, params object[] paramList) => Add("Fatal", message + " " + exception.Message, paramList);
    public void ErrorException(string message, Exception exception, params object[] paramList) => Add("Error", message + " " + exception.Message, paramList);
    public void LogMultiline(string message, LogSeverity severity, StringBuilder additionalContent) => Add(severity.ToString(), message, null);
    public void Log(LogSeverity severity, string message, params object[] paramList) => Add(severity.ToString(), message, paramList);
    public void Log(LogSeverity severity, ReadOnlyMemory<char> message) => Add(severity.ToString(), message.ToString(), null);
    public void Error(ReadOnlyMemory<char> message) => Add("Error", message.ToString(), null);
    public void Warn(ReadOnlyMemory<char> message) => Add("Warn", message.ToString(), null);
    public void Info(ReadOnlyMemory<char> message) => Add("Info", message.ToString(), null);
    public void Debug(ReadOnlyMemory<char> message) => Add("Debug", message.ToString(), null);
}

/// <summary>A folder that is deleted when the test ends.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("subfinder-test-").FullName;

    public string File(string name, string content = "x")
    {
        var path = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { }
    }
}
