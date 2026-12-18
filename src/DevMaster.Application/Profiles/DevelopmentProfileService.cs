using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Application.Profiles;

public sealed class DevelopmentProfileService : IDevelopmentProfileService
{
    private readonly IDevMasterStore _store;

    public DevelopmentProfileService(IDevMasterStore store)
    {
        _store = store;
    }

    public async Task<IReadOnlyList<DevelopmentProfile>> ListAllProfilesAsync(CancellationToken cancellationToken = default)
    {
        var custom = await _store.ListCustomProfilesAsync(cancellationToken).ConfigureAwait(false);
        return BuiltInDevelopmentProfiles.All.Concat(custom).ToList();
    }

    public async Task SaveCustomProfileAsync(DevelopmentProfile profile, CancellationToken cancellationToken = default)
    {
        if (BuiltInDevelopmentProfiles.All.Any(p => p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainValidationException([$"Built-in profile '{profile.Id}' cannot be overwritten directly. Duplicate it under a custom ID."]);
        }

        var normalized = profile with { IsBuiltIn = false };
        await _store.SaveCustomProfileAsync(normalized, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteCustomProfileAsync(string profileId, CancellationToken cancellationToken = default)
    {
        if (BuiltInDevelopmentProfiles.All.Any(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainValidationException([$"Built-in profile '{profileId}' cannot be deleted."]);
        }

        await _store.DeleteCustomProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
    }

    public ProfileValidationReport ValidateProfile(DevelopmentProfile profile, IReadOnlyList<DetectionResult> detections) =>
        BuiltInDevelopmentProfiles.Evaluate(profile, detections);
}
