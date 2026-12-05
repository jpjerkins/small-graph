namespace SmallFactory.Application;

/// <summary>Reads files outside the runs directory.</summary>
public interface IFileReader
{
    bool Exists(string path);
    byte[] ReadAllBytes(string path);
}
