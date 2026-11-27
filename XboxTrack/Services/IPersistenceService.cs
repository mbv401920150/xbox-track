using XboxTrack.Models;

namespace XboxTrack.Services;

public interface IPersistenceService
{
    Task<(string GistId, XboxTrackUserData Data)> ConnectAndLoadAsync(
        string token,
        string? knownGistId = null,
        CancellationToken ct = default);

    Task<XboxTrackUserData> LoadAsync(
        string token,
        string gistId,
        CancellationToken ct = default);

    Task SaveAsync(
        string token,
        string gistId,
        XboxTrackUserData data,
        CancellationToken ct = default);
}
