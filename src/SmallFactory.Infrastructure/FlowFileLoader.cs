using SmallFactory.Application;
using SmallFactory.Domain;

namespace SmallFactory.Infrastructure;

public sealed class FlowFileLoader : IFlowLoader
{
    public Flow Load(string path) => FlowLoader.Load(path);
}
