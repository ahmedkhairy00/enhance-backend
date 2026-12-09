using Enhance.Api.Infrastructure.Email;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The file sender writes one file per message. Two messages to one address in the same second used to land on the
/// same file name, so the second silently replaced the first and the outbox looked as though one had never been sent.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class FileSenderTests
{
    private readonly ApiFactory _factory;

    public FileSenderTests(ApiFactory factory) => _factory = factory;

    private static string[] FilesFor(string outbox, string address) =>
        Directory.Exists(outbox) ? Directory.GetFiles(outbox, $"*{address}*") : [];

    [Fact]
    public async Task Two_messages_to_one_address_in_the_same_second_are_two_files()
    {
        const string address = "twice@alpha.local";
        var outbox = _factory.OutboxPath;
        var before = FilesFor(outbox, address).Length;

        using var scope = _factory.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        Assert.Equal("File", sender.Provider);

        await sender.SendAsync(new EmailMessage(address, "Twice", "First message", "<p>One</p>"), CancellationToken.None);
        await sender.SendAsync(new EmailMessage(address, "Twice", "Second message", "<p>Two</p>"), CancellationToken.None);

        var files = FilesFor(outbox, address);
        Assert.Equal(before + 2, files.Length);

        // And the two are different messages, not one message written twice.
        var subjects = files.Select(file => File.ReadAllText(file)).ToList();
        Assert.Contains(subjects, text => text.Contains("First message"));
        Assert.Contains(subjects, text => text.Contains("Second message"));
    }
}
