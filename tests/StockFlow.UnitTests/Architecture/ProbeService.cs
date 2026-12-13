using StockFlow.Application.Common;

// Namespace starts with StockFlow.Application so the conventional registration picks it up.
namespace StockFlow.Application.ArchitectureProbe;

public interface IProbeService
{
    Task<int> CountAsync();
    int Value();
    Task FailAsync();
}

public sealed class ProbeService(OperationScopeMarker marker) : IProbeService
{
    public Task<int> CountAsync() => Task.FromResult(marker.IsActive ? 1 : 0);
    public int Value() => marker.IsActive ? 1 : 0;
    public async Task FailAsync()
    {
        await Task.Yield();
        throw new InvalidOperationException("boom");
    }
}
