using System.Xml.Linq;

namespace SmallFactory.Application;

/// <summary>A Run's persisted state and its run-directory layout.</summary>
public interface IRunStore
{
    string RunsDir { get; }
    string RunDir(string runId);
    string JobsDir(string runId);
    string IntentCopy(string runId);
    /// <summary>Lays out a new Run's directory, keeps a copy of its Intent and saves it.</summary>
    void Create(RunRecord run, string intentPath);
    bool Exists(string runId);
    RunRecord Load(string runId);
    void Save(RunRecord run);
    IJournal OpenJournal(string runId);
    /// <summary>Every Run directory's name, in ordinal order.</summary>
    IReadOnlyList<string> RunIds();
    IEnumerable<string> JournalLines(string runId);

    // Files inside the runs directory, by absolute path.

    /// <summary>Creates the directory and its parents; a no-op if it exists.</summary>
    void CreateDir(string path);
    /// <summary>Writes the file, creating missing parent directories.</summary>
    void WriteFile(string path, string text);
    /// <summary>Copies a file in, overwriting, creating missing parent directories.</summary>
    void CopyIn(string sourcePath, string path);
    bool FileExists(string path);
    string ReadFile(string path);
    byte[] ReadBytes(string path);
    DateTime LastWriteUtc(string path);
    XDocument LoadXml(string path);
    /// <summary>Full paths of the matching files, in ordinal order; empty if <paramref name="dir"/> doesn't exist.</summary>
    IReadOnlyList<string> Files(string dir, string pattern, bool recursive);
    /// <summary>Deletes the directory recursively; a no-op if absent.</summary>
    void DeleteDir(string path);
}
