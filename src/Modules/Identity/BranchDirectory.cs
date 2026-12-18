using Ims.Modules.Identity;
using Ims.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Identity;

public sealed class BranchDirectory : IBranchDirectory
{
    private readonly DbContext _db;

    public BranchDirectory(DbContext db) => _db = db;

    public Task<bool> ExistsAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        _db.Set<Branch>().AnyAsync(b => b.Id == branchId && b.IsActive, cancellationToken);

    public async Task<Guid?> GetDefaultBranchIdAsync(CancellationToken cancellationToken = default) =>
        await _db.Set<Branch>()
            .Where(b => b.IsActive)
            .OrderByDescending(b => b.IsDefault).ThenBy(b => b.CreatedAt)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<BranchInfo>> ListAsync(bool includeInactive = false, CancellationToken cancellationToken = default)
    {
        var query = _db.Set<Branch>().AsNoTracking().AsQueryable();
        if (!includeInactive) query = query.Where(b => b.IsActive);
        var rows = await query.OrderByDescending(b => b.IsDefault).ThenBy(b => b.Name).ToListAsync(cancellationToken);
        return rows.Select(b => new BranchInfo(b.Id, b.Name, b.Code, b.IsDefault, b.IsActive)).ToList();
    }
}
