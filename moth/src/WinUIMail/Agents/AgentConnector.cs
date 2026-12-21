using System.IO.Pipes;
using System.Text;

namespace WinUIMail.Agents;

/// <summary>
/// What an agent's app starts (moth-agent.exe --agent KEY, an alias of Moth itself): it passes messages between the
/// agent and the running Moth, and decides nothing. No window opens.
/// </summary>
internal static class AgentConnector
{
    public const string Argument = "--agent";

#if MOTH_DEV
    public const string PipeName = "MothDev.Agents";
    public const string Alias = "moth-dev-agent.exe";
#else
    public const string PipeName = "Moth.Agents";
    public const string Alias = "moth-agent.exe";
#endif

    /// <summary>What Moth answers when the key is good; anything else is the reason it isn't.</summary>
    public const string Welcome = "OK";

    /// <summary>Runs until either side stops. Returns the exit code; problems are written to the error output.</summary>
    public static async Task<int> RunAsync(string? key)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.ConnectAsync(3000).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return Fail(2, "Moth isn't available. Open Moth and turn on Settings > Agents.");
            }

            await pipe.WriteAsync(Encoding.UTF8.GetBytes(key + "\n")).ConfigureAwait(false);
            if (await ReadLineAsync(pipe, default).ConfigureAwait(false) is var answer && answer != Welcome)
                return Fail(3, answer ?? "Moth closed the connection.");

            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            await Task.WhenAny(CopyAsync(input, pipe), CopyAsync(pipe, output)).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(1, ex.Message);
        }
    }

    /// <summary>Reads a short line byte by byte, so nothing after it is taken. Null when the other side closed or it is too long.</summary>
    public static async Task<string?> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var line = new List<byte>();
        var one = new byte[1];
        while (line.Count < 500 && await stream.ReadAsync(one, ct).ConfigureAwait(false) == 1)
        {
            if (one[0] == '\n') return Encoding.UTF8.GetString([.. line]);
            line.Add(one[0]);
        }

        return null;
    }

    private static int Fail(int code, string message)
    {
        Console.Error.WriteLine(message);
        return code;
    }

    private static async Task CopyAsync(Stream from, Stream to)
    {
        var buffer = new byte[16 * 1024];
        int count;
        while ((count = await from.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
            await to.FlushAsync().ConfigureAwait(false);
        }
    }
}
