using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

public sealed class DiskFiles : IFileReader
{
    public bool Exists(string path) => File.Exists(path);
    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);
}
