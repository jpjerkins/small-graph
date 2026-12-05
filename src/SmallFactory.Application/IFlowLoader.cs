using SmallFactory.Domain;

namespace SmallFactory.Application;

public sealed class InvalidFlowException(string message) : Exception(message);

public interface IFlowLoader
{
    /// <exception cref="InvalidFlowException">The flow file is missing or invalid.</exception>
    Flow Load(string path);
}
