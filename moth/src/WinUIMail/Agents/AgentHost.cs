using System.IO.Pipes;
using System.Text;
using WinUIMail.Core.Agents;
using WinUIMail.Services;

namespace WinUIMail.Agents;

/// <summary>
/// Lets connected agents reach this Moth, while Settings > Agents is on: waits on a pipe only this Windows account can
/// open, and checks each agent's key. While it's off there is no pipe.
/// </summary>
public sealed class AgentHost(AgentStore store, AgentReader reader)
{
    private readonly object _gate = new();
    private CancellationTokenSource? _running;

    /// <summary>Raised (on any thread) after an agent did something.</summary>
    public event EventHandler? ActivityChanged;

    public bool IsOn
    {
        get { lock (_gate) return _running is not null; }
    }

    /// <summary>Starts or stops letting agents in. Stopping also ends the connections that are open.</summary>
    public void Set(bool on)
    {
        lock (_gate)
        {
            if (on == _running is not null) return;
            if (on)
            {
                _running = new CancellationTokenSource();
                _ = Task.Run(() => ListenAsync(_running.Token));
            }
            else
            {
                _running!.Cancel();
                _running = null;
            }
        }
    }

    private async Task ListenAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(AgentConnector.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(() => ServeAsync(connected, stop), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                CrashReporter.Report(ex, "Waiting for agents");
                await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                if (pipe is not null) await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        try
        {
            await using (pipe.ConfigureAwait(false))
            {
                string? key;
                using (var soon = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    soon.CancelAfter(TimeSpan.FromSeconds(5));
                    key = await AgentConnector.ReadLineAsync(pipe, soon.Token).ConfigureAwait(false);
                }

                var known = key is not null && await store.FindByKeyAsync(key, stop).ConfigureAwait(false) is not null;
                await pipe.WriteAsync(Encoding.UTF8.GetBytes((known ? AgentConnector.Welcome : Refusal) + "\n"), stop).ConfigureAwait(false);
                // In a class of its own, so the MCP library is only loaded once an agent connects.
                if (known) await AgentSession.RunAsync(pipe, this, key!, stop).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The agent left, or agents were turned off.
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Serving an agent");
        }
    }

    private const string Refusal = "This agent isn't connected to Moth. Connect it in Settings > Agents.";

    /// <summary>
    /// Does one request. The agent is looked up again each time, so disconnecting it, or changing its accounts, works
    /// at once. <paramref name="describe"/> gives the line for the activity list.
    /// </summary>
    internal async Task<T> DoAsync<T>(string key, Func<AgentReader, AgentConnection, Task<T>> request, Func<T, string> describe)
    {
        if (!IsOn) throw new AgentRefusedException("Agents are turned off in Moth.");
        var agent = await store.FindByKeyAsync(key).ConfigureAwait(false) ?? throw new AgentRefusedException(Refusal);
        var result = await request(reader, agent).ConfigureAwait(false);
        await store.LogAsync(agent, describe(result), DateTimeOffset.UtcNow).ConfigureAwait(false);
        ActivityChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }
}
