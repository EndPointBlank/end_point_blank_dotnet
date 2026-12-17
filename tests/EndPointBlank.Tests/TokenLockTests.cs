namespace EndPointBlank.Tests;

/// <summary>Invalidate and Clear run on async paths; they must never wait for a mint's network call.</summary>
public class TokenLockTests
{
    [Fact]
    public async Task Invalidate_and_clear_do_not_wait_for_a_mint_in_progress()
    {
        var intake = new HangingServer();
        await using var runtime = new EndPointBlankRuntime(TestRuntime.Options(), intakeHandler: intake);
        using var cancel = new CancellationTokenSource();
        var mint = runtime.AccessTokens.TokenResultAsync("https://provider.test/orders", cancel.Token);
        await Tests.AspNetCore.TestApp.WaitForAsync(() => intake.Calls > 0, "the mint to reach intake");

        await Task.Run(() => runtime.AccessTokens.Invalidate("stale")).WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Run(runtime.AccessTokens.Clear).WaitAsync(TimeSpan.FromSeconds(2));

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mint);
    }
}
