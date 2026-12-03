using Application.Common.Utility.Security;
using Domain.Common;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Infrastructure.Data.Interceptors;

public class AuditableEntityInterceptor : SaveChangesInterceptor
{
    private readonly AuthService AuthService;

    public AuditableEntityInterceptor(AuthService AuthService)
    {
        this.AuthService = AuthService;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        UpdateEntities(eventData.Context);

        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        UpdateEntities(eventData.Context);

        return base.SavingChangesAsync(eventData, result, cancellationToken);
        
    }

    public void UpdateEntities(DbContext? context)
    {
        if (context == null) return;

        foreach (var entry in context.ChangeTracker.Entries<BaseEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.Created = DateTime.Now;
            }
            
        }

        foreach (var entry in context.ChangeTracker.Entries<CreateAuditedEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedBy = AuthService.GetUserGUID();
                entry.Entity.CreatedByIP = AuthService.GetIpAddress();
            }
        }

        foreach (var entry in context.ChangeTracker.Entries<ModificationAuditedEntity>())
        {
            if (entry.State == EntityState.Modified || entry.State == EntityState.Added)
            {
                entry.Entity.LastModifiedBy = AuthService.GetUserGUID();
                entry.Entity.LastModifiedByIP = AuthService.GetIpAddress();
                entry.Entity.LastModified = DateTime.Now;
            }
        }

        // ReportCategory inherits PrivateAuditedEntity, not AuditedEntity.
        // Preserve the existing organization assignment; only supply required audit metadata.
        foreach (var entry in context.ChangeTracker.Entries<ReportCategory>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedBy = AuthService.GetUserGUID();
                entry.Entity.CreatedByIP = AuthService.GetIpAddress();
            }
            if (entry.State == EntityState.Added || entry.State == EntityState.Modified)
            {
                entry.Entity.LastModifiedBy = AuthService.GetUserGUID();
                entry.Entity.LastModifiedByIP = AuthService.GetIpAddress();
                entry.Entity.LastModified = DateTime.Now;
            }
        }

        foreach (var entry in context.ChangeTracker.Entries<AuditedEntity>())
        {
            if (entry.State == EntityState.Deleted)
            {
                entry.Entity.DeletedBy = AuthService.GetUserGUID();
                entry.Entity.DeletedByIP = AuthService.GetIpAddress();
                entry.Entity.Deleted = DateTime.Now;
                entry.Entity.IsDelete = true;
                entry.State = EntityState.Modified;
            }
        }
    }

  
}

public static class Extensions
{
    public static bool HasChangedOwnedEntities(this EntityEntry entry)
    {
        return entry.References.Any(r =>
            r.TargetEntry != null &&
            r.TargetEntry.Metadata.IsOwned() &&
            (r.TargetEntry.State == EntityState.Added || r.TargetEntry.State == EntityState.Modified));
    }
}