namespace Flow.Cluster;

public interface ILingerGrain : IGrainWithIntegerKey
{
    Task Linger();
}

public sealed class LingerGrain : Grain, ILingerGrain
{
    public Task Linger() => Task.Delay(TimeSpan.FromMilliseconds(600));
}
