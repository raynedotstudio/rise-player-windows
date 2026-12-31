using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>A request for the shell to make.</summary>
/// <param name="Headers">Pairs of a name and a value. They win over the shell's own.</param>
/// <param name="ContentType">The type of <see cref="Body"/>, for a POST; null for a GET.</param>
/// <param name="MaxBytes">An answer longer than this is cut off there.</param>
/// <param name="TimeoutMs">How long to wait, when that is less than the shell's usual.</param>
/// <param name="IsExtra">Whether it need not be tried while the computer is offline.</param>
/// <param name="OnlyTypes">
/// When not empty, the answer's body is read only if its media type contains one of these: anything else could be a
/// broadcast that never ends.
/// </param>
public sealed record RiseRequest(
    string Url, string[][] Headers, string? ContentType, int? MaxBytes, int? TimeoutMs, bool IsExtra, string[] OnlyTypes)
{
    [JsonIgnore]
    public byte[] Body { get; init; } = [];
}

/// <summary>How a request ended: its HTTP status, or 0 when there was no answer.</summary>
public readonly record struct RiseResponse(int Status, byte[] Body)
{
    /// <summary>Where the answer came from, after any redirects.</summary>
    public string? Url { get; init; }

    public string? MediaType { get; init; }
}

/// <summary>What the shell can leave to the shared core.</summary>
[Flags]
public enum RiseCoreTasks : uint
{
    None = 0,
    /// <summary>The network requests, and keeping the time.</summary>
    Network = 1,
    /// <summary>Encrypting the sign-ins for this user on this computer.</summary>
    Secrets = 2,
    /// <summary>The web views the services' players run in.</summary>
    Browser = 4,
}

/// <summary>What <see cref="RiseClient"/> needs of the platform. Called on any thread, from several at a time.</summary>
public interface IRiseClientShell
{
    /// <summary>Makes a request, unless that is left to the core. One that throws counts as having had no answer.</summary>
    Task<RiseResponse> SendAsync(RiseRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>Encrypts a secret so that only this user on this computer can read it back, unless that is left to the core.</summary>
    byte[] Protect(ReadOnlySpan<byte> plain) => throw new NotSupportedException();

    byte[] Unprotect(ReadOnlySpan<byte> secret) => throw new NotSupportedException();

    void Log(string line);
}

/// <summary>
/// The streaming services' client shared with the macOS and Linux apps (<c>rise-player-core/rise-core/src/streaming/client</c>).
/// It decides what to ask and reads the answers; the core makes the requests, or <see cref="IRiseClientShell"/> does.
/// There should be one for the whole program, as it remembers what the services said.
/// </summary>
public sealed class RiseClient : IDisposable
{
    private readonly RiseClientHandle client;
    private readonly IRiseClientShell shell;
    private readonly ConcurrentDictionary<ulong, Question> questions = new();

    // Requests and waits that the client has not been answered yet.
    private readonly ConcurrentDictionary<ulong, CancellationTokenSource> requests = new();
    private ulong lastQuestion;

    /// <param name="folder">Where the sign-ins and the library are kept.</param>
    /// <param name="cacheFolder">Where to keep what can be found again.</param>
    /// <param name="coreDoes">What <paramref name="shell"/> is not asked to do.</param>
    public unsafe RiseClient(string folder, string cacheFolder, IRiseClientShell shell, RiseCoreTasks coreDoes = RiseCoreTasks.None)
    {
        this.shell = shell;
        var self = GCHandle.Alloc(this);
        try
        {
            Check(RiseNative.rise_client_open(folder, cacheFolder, coreDoes, &OnEvent, GCHandle.ToIntPtr(self), out var handle));
            client = new RiseClientHandle(handle, self);
        }
        catch
        {
            self.Free();
            throw;
        }
    }

    /// <summary>Raised after somebody signed in to a service, or out of it, with the service's name as JSON.</summary>
    public event Action<string>? SessionChanged;

    /// <summary>Raised when the songs of the fused library are not the ones they were.</summary>
    public event Action? LibraryChanged;

    /// <summary>Raised when <c>libraryStatus</c> has something new to say.</summary>
    public event Action? LibraryStatusChanged;

    /// <summary>
    /// Raised, unless that is left to the core, to have something done with the web view of a service's player, which <c>PlayerOrder</c> in
    /// <c>rise_core.h</c> describes. A handler gives null for an order that is not its own, and otherwise a task that
    /// ends when it is done; it must not do it, or call the client, before it returns.
    /// </summary>
    public event Func<string, Task?>? PlayerOrdered;

    /// <summary>Raised when something happened in a service's player, with what <c>PlayerEvent</c> describes.</summary>
    public event Action<string>? PlayerHappened;

    internal RiseClientHandle Owned => client;

    /// <summary>What a service's player is doing now; <paramref name="service"/> is a <c>RiseWebService</c>.</summary>
    public RiseWebState PlayerState(int service)
    {
        Check(RiseNative.rise_client_player_state(client, service, out var state));
        return state;
    }

    /// <summary>Asks about the sign-ins and what is known already, which needs no network. It may read and decrypt a file.</summary>
    public T? Call<T>(string method, RiseArguments? arguments, JsonTypeInfo<T> type) => TakeJson(Call(method, arguments), type);

    /// <summary>As <see cref="Call{T}"/>, for a method that answers with the bytes of something.</summary>
    public byte[] CallForBytes(string method, RiseArguments? arguments) => TakeBytes(Call(method, arguments));

    private unsafe RiseBuffer Call(string method, RiseArguments? arguments)
    {
        fixed (byte* args = arguments is null ? "{}\0"u8 : arguments.Finish())
        {
            Check(RiseNative.rise_client_call(client, method, args, out var answer));
            return answer;
        }
    }

    /// <summary>Asks something the library helps to answer and that needs no network, as <c>rise_client_call_library</c> has it.</summary>
    /// <param name="library">Null when it cannot be read.</param>
    public unsafe T? Call<T>(string method, RiseHubCatalog? library, RiseArguments arguments, JsonTypeInfo<T> type)
    {
        fixed (byte* args = arguments.Finish())
        {
            Check(library is null
                ? RiseNative.rise_client_call_library(client, 0, method, args, out var answer)
                : RiseNative.rise_client_call_library(client, library.Owned, method, args, out answer));
            return TakeJson(answer, type);
        }
    }

    /// <summary>Asks the services something.</summary>
    /// <exception cref="UnauthorizedAccessException">The service no longer accepts the sign-in.</exception>
    /// <exception cref="InvalidOperationException">The service answered with something that cannot be read.</exception>
    public Task<T?> AskAsync<T>(string method, RiseArguments? arguments, JsonTypeInfo<T> type, CancellationToken cancellationToken = default) =>
        AskAsync(id => Start(id, method, arguments), json => JsonSerializer.Deserialize(json, type), cancellationToken);

    /// <summary>As <see cref="AskAsync{T}(string, RiseArguments?, JsonTypeInfo{T}, CancellationToken)"/>, for a method that answers with the bytes of something.</summary>
    public async Task<byte[]> AskForBytesAsync(string method, RiseArguments? arguments, CancellationToken cancellationToken = default) =>
        (await AskAsync(id => Start(id, method, arguments), bytes => bytes.ToArray(), cancellationToken).ConfigureAwait(false))!;

    /// <summary>Asks something the library helps to answer, as <c>rise_client_ask_library</c> has it.</summary>
    /// <param name="library">Null when it cannot be read.</param>
    public Task<T?> AskAsync<T>(string method, RiseHubCatalog? library, RiseArguments arguments, JsonTypeInfo<T> type, CancellationToken cancellationToken = default) =>
        AskAsync(id => Start(id, method, library, arguments), json => JsonSerializer.Deserialize(json, type), cancellationToken);

    private unsafe void Start(ulong id, string method, RiseHubCatalog? library, RiseArguments arguments)
    {
        fixed (byte* args = arguments.Finish())
            Check(library is null
                ? RiseNative.rise_client_ask_library(client, id, 0, method, args)
                : RiseNative.rise_client_ask_library(client, id, library.Owned, method, args));
    }

    private async Task<T?> AskAsync<T>(Action<ulong> start, ReadAnswer<T> read, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref lastQuestion);
        var question = new Question<T>(read);
        questions[id] = question;
        try
        {
            // Off the calling thread: starting can read a file, and does everything up to the first request.
            await Task.Run(() => start(id), cancellationToken).ConfigureAwait(false);
            using var cancelling = cancellationToken.UnsafeRegister(_ => Cancel(id, cancellationToken), null);
            return await question.Answer.ConfigureAwait(false);
        }
        finally
        {
            questions.TryRemove(id, out _);
        }
    }

    /// <summary>Closes the client. Its questions end as cancelled.</summary>
    public void Dispose()
    {
        // Calls still running on other threads keep the client itself alive until they return.
        client.Dispose();
        foreach (var question in questions.Values) question.Cancel(default);
        foreach (var request in requests.Values) request.Cancel();
    }

    private unsafe void Start(ulong id, string method, RiseArguments? arguments)
    {
        fixed (byte* args = arguments is null ? "{}\0"u8 : arguments.Finish())
            Check(RiseNative.rise_client_start(client, id, method, args));
    }

    private void Cancel(ulong id, CancellationToken cancellationToken)
    {
        if (!questions.TryGetValue(id, out var question)) return;
        question.Cancel(cancellationToken);
        try
        {
            RiseNative.rise_client_cancel(client, id);
        }
        catch (ObjectDisposedException)
        {
            // Closed meanwhile, which ends every question.
        }
    }

    // The client is told exactly once how each request ended, whatever happens to it.
    private async Task RunAsync(ulong id, Func<CancellationToken, Task<RiseResponse>> run)
    {
        var cancellation = new CancellationTokenSource();
        requests[id] = cancellation;
        var response = new RiseResponse(0, []);
        try
        {
            response = await run(cancellation.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested) System.Diagnostics.Debug.WriteLine(ex);
        }
        requests.TryRemove(id, out _);
        if (cancellation.IsCancellationRequested) return;
        try
        {
            Answer(id, response);
        }
        catch (ObjectDisposedException)
        {
            // Closed meanwhile.
        }
    }

    private unsafe void Answer(ulong id, RiseResponse response)
    {
        fixed (byte* body = response.Body)
            RiseNative.rise_client_answer(client, id, (ushort)response.Status, body, (nuint)response.Body.Length, response.Url, response.MediaType);
    }

    private void Handle(RiseClientEvent happened, ulong id, ReadOnlySpan<byte> text, ReadOnlySpan<byte> data, nint sink)
    {
        switch (happened)
        {
            case RiseClientEvent.Send:
                var request = JsonSerializer.Deserialize(text, RiseClientJson.Default.RiseRequest)! with { Body = data.ToArray() };
                _ = RunAsync(id, token => shell.SendAsync(request, token));
                break;
            case RiseClientEvent.Wait:
                var delay = int.Parse(text, CultureInfo.InvariantCulture);
                _ = RunAsync(id, async token =>
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    return new RiseResponse(0, []);
                });
                break;
            case RiseClientEvent.Abandon:
                if (requests.TryRemove(id, out var running)) running.Cancel();
                break;
            case RiseClientEvent.Protect:
                Fill(sink, shell.Protect(data));
                break;
            case RiseClientEvent.Unprotect:
                Fill(sink, shell.Unprotect(data));
                break;
            case RiseClientEvent.SessionChanged:
                SessionChanged?.Invoke(Encoding.UTF8.GetString(text));
                break;
            case RiseClientEvent.Log:
                shell.Log(Encoding.UTF8.GetString(text));
                break;
            case RiseClientEvent.LibraryChanged:
                LibraryChanged?.Invoke();
                break;
            case RiseClientEvent.LibraryStatusChanged:
                LibraryStatusChanged?.Invoke();
                break;
            case RiseClientEvent.PlayerOrder:
                Order(id, Encoding.UTF8.GetString(text));
                break;
            case RiseClientEvent.PlayerEvent:
                PlayerHappened?.Invoke(Encoding.UTF8.GetString(text));
                break;
            case RiseClientEvent.Finished:
                if (questions.TryGetValue(id, out var finished)) finished.Finish(data);
                break;
            case RiseClientEvent.Failed:
                if (questions.TryGetValue(id, out var failed)) failed.Fail(new InvalidOperationException(Encoding.UTF8.GetString(text)));
                break;
            case RiseClientEvent.SignedOut:
                if (questions.TryGetValue(id, out var refused)) refused.Fail(new UnauthorizedAccessException(Encoding.UTF8.GetString(text)));
                break;
        }
    }

    // Only an order with an id wants to know how it went.
    private void Order(ulong id, string order)
    {
        Task? done = null;
        foreach (var handler in PlayerOrdered?.GetInvocationList() ?? []) done ??= ((Func<string, Task?>)handler)(order);
        if (id == 0) _ = done?.ContinueWith(static task => System.Diagnostics.Debug.WriteLine(task.Exception), TaskContinuationOptions.OnlyOnFaulted);
        else _ = RunAsync(id, _ => AnswerAsync(done));
    }

    private static async Task<RiseResponse> AnswerAsync(Task? done)
    {
        try
        {
            await (done ?? throw new InvalidOperationException("There is no web view.")).ConfigureAwait(false);
            return new RiseResponse(200, []);
        }
        catch (Exception ex)
        {
            return new RiseResponse(0, Encoding.UTF8.GetBytes(ex.Message));
        }
    }

    private static unsafe void Fill(nint sink, byte[] bytes)
    {
        fixed (byte* data = bytes) RiseNative.rise_sink_write(sink, data, (nuint)bytes.Length);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnEvent(nint context, RiseClientEvent happened, ulong id, byte* text, nuint textLength, byte* data, nuint dataLength, nint sink)
    {
        if (GCHandle.FromIntPtr(context).Target is not RiseClient self) return;
        try
        {
            self.Handle(happened, id, new ReadOnlySpan<byte>(text, checked((int)textLength)), new ReadOnlySpan<byte>(data, checked((int)dataLength)), sink);
        }
        catch (Exception ex)
        {
            // Nothing may be thrown into the client. An empty sink tells it that a secret could not be read or kept.
            System.Diagnostics.Debug.WriteLine(ex);
            if (happened is RiseClientEvent.Protect or RiseClientEvent.Unprotect) self.shell.Log($"{happened} failed: {ex.Message}");
        }
    }

    private delegate T? ReadAnswer<T>(ReadOnlySpan<byte> answer);

    private abstract class Question
    {
        public abstract void Finish(ReadOnlySpan<byte> data);
        public abstract void Fail(Exception reason);
        public abstract void Cancel(CancellationToken cancellationToken);
    }

    private sealed class Question<T>(ReadAnswer<T> read) : Question
    {
        // What waits for the answer must not run on the client's thread, inside its call.
        private readonly TaskCompletionSource<T?> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T?> Answer => answer.Task;

        public override void Finish(ReadOnlySpan<byte> data)
        {
            try
            {
                answer.TrySetResult(read(data));
            }
            catch (JsonException ex)
            {
                answer.TrySetException(ex);
            }
        }

        public override void Fail(Exception reason) => answer.TrySetException(reason);
        public override void Cancel(CancellationToken cancellationToken) => answer.TrySetCanceled(cancellationToken);
    }
}

/// <summary>Mirrors <c>RiseClientEvent</c> in <c>rise_core.h</c>, which says what each one means.</summary>
internal enum RiseClientEvent
{
    Send = 0,
    Wait = 1,
    Abandon = 2,
    Protect = 3,
    Unprotect = 4,
    SessionChanged = 5,
    Log = 6,
    LibraryStatusChanged = 7,
    Finished = 8,
    Failed = 9,
    SignedOut = 10,
    LibraryChanged = 11,
    PlayerOrder = 12,
    PlayerEvent = 13,
}

internal sealed class RiseClientHandle : SafeHandle
{
    // Keeps what the client calls back alive for as long as the client itself.
    private GCHandle owner;

    public RiseClientHandle(nint handle, GCHandle owner) : base(0, true)
    {
        this.owner = owner;
        SetHandle(handle);
    }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        RiseNative.rise_client_close(handle);
        owner.Free();
        return true;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RiseRequest))]
internal sealed partial class RiseClientJson : JsonSerializerContext;
