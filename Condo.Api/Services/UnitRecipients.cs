using Condo.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Condo.Api.Services;

/// <summary>A quien se le avisa por una unidad: propietarios y residentes vigentes (con usuario de la app), sin repetir.</summary>
public static class UnitRecipients
{
    public static async Task<List<Guid>> ResolveAsync(ICondoDbContext dbContext, Guid unitId, CancellationToken cancellationToken)
    {
        var owners = await dbContext.UnitOwners.AsNoTracking()
            .Where(x => !x.IsDeleted && x.UnitId == unitId)
            .Select(x => x.OwnerId)
            .ToListAsync(cancellationToken);
        var residents = await dbContext.UnitResidents.AsNoTracking()
            .Where(x => !x.IsDeleted && x.EndDate == null && x.UnitId == unitId
                        && x.Resident != null && x.Resident.ApplicationUserId != null)
            .Select(x => x.Resident!.ApplicationUserId!.Value)
            .ToListAsync(cancellationToken);
        return owners.Concat(residents).Distinct().ToList();
    }
}
