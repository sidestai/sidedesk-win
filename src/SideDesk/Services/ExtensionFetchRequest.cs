using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SideDesk.Services;

internal sealed class ExtensionFetchRequest
{
    private readonly ConcurrentDictionary<Guid, byte> Responded = new();
    private readonly ConcurrentQueue<(bool ok, string value, string error)> Responses = new();
    private readonly HashSet<Guid> ExpectedClients;

    public int ExpectedClientCount { get; }
    public TaskCompletionSource<(bool ok, string value, string error)> FirstResponse { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<(bool ok, string value, string error)> Completion { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ExtensionFetchRequest(IReadOnlyCollection<Guid> expectedClients)
    {
        ExpectedClients = new HashSet<Guid>(expectedClients);
        ExpectedClientCount = Math.Max(1, ExpectedClients.Count);
    }

    public void Record(Guid clientId, bool ok, string value, string error)
    {
        if (!ExpectedClients.Contains(clientId) || !Responded.TryAdd(clientId, 0)) return;
        var response = (ok, value, error);
        Responses.Enqueue(response);
        FirstResponse.TrySetResult(response);
        if (ok || error == "reloading" || Responded.Count >= ExpectedClientCount)
            Completion.TrySetResult(SelectBest());
    }

    public (bool ok, string value, string error) BestResponse()
        => Responses.TryPeek(out var response) ? response : (false, "", "no_response");

    public bool AllTabNotOpen => Responded.Count == ExpectedClientCount && Responses.All(r => r.error == "tab_not_open");

    private (bool ok, string value, string error) SelectBest()
    {
        foreach (var response in Responses)
            if (response.ok) return response;
        foreach (var response in Responses)
            if (response.error == "reloading") return response;
        return BestResponse();
    }
}
