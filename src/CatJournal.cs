using System;
using System.IO;
using UnityEngine;

namespace DVCat
{
    // Switches set from the mod settings. Kept apart from Main so offline checks can use them.
    internal static class CatDebug
    {
        internal static bool FadeLeaps;
    }

    // One readable line per decision, so a failed journey can be reconstructed.
    internal static class CatJournal
    {
        const long MaximumBytes = 8 * 1024 * 1024;
        static StreamWriter writer;
        static long written;
        internal static string Path { get; private set; }
        internal static Action<string> Listener;

        internal static void Open(string directory)
        {
            Close();
            try
            {
                Path = System.IO.Path.Combine(directory, "cat-journal.log");
                string previous = System.IO.Path.Combine(directory, "cat-journal.previous.log");
                if (File.Exists(previous)) File.Delete(previous);
                if (File.Exists(Path)) File.Move(Path, previous);
                writer = new StreamWriter(Path, false) { AutoFlush = true };
                written = 0;
                Write("Journal opened");
            }
            catch (Exception ex) { writer = null; Debug.LogWarning("DV CAT journal unavailable: " + ex.Message); }
        }

        internal static void Write(string line)
        {
            Listener?.Invoke(line);
            if (writer == null || written > MaximumBytes) return;
            try
            {
                string text = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line;
                writer.WriteLine(text);
                written += text.Length + 2;
                if (written > MaximumBytes) writer.WriteLine("Journal size limit reached; stopping until next session");
            }
            catch (Exception) { Close(); }
        }

        internal static void Close()
        {
            try { writer?.Dispose(); } catch (Exception) { }
            writer = null;
        }
    }
}
