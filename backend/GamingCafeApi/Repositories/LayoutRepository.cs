using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Repositories;

public sealed class LayoutRepository(GamingCafeDbContext db)
{
    public IQueryable<PcLayout> Layouts => db.Set<PcLayout>();
    public IQueryable<PcStation> Stations => db.Set<PcStation>();
    public void Add(PcLayout layout) => db.Add(layout);
    public void Remove(PcLayout layout) => db.Remove(layout);
    public void Remove(PcStation station) => db.Remove(station);
}
