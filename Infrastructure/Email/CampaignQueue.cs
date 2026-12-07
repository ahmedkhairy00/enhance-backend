using System.Threading.Channels;

namespace Enhance.Api.Infrastructure.Email;

public sealed class CampaignQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    public ValueTask EnqueueAsync(Guid campaignId, CancellationToken ct = default) =>
        _channel.Writer.WriteAsync(campaignId, ct);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}
