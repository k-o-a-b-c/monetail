namespace Monetail.Api.Persistence;

/// <summary>ホスト開始時にDBを検証し、不適合なDBではHTTP待受けを開始しない。</summary>
internal sealed class DatabaseStartupValidation(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        await DatabaseInitializer.ValidateStartupAsync(database, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
