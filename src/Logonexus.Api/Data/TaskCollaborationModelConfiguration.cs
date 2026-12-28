using Logonexus.Core.Models;
using Logonexus.Module.Identity.Models;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Data;

public static class TaskCollaborationModelConfiguration
{
    public static void ConfigureTaskCollaboration(this ModelBuilder model)
    {
        model.Entity<TaskComment>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Body).HasMaxLength(4000);
            b.Property(x => x.AuthorName).HasMaxLength(256);
            b.HasIndex(x => new { x.TaskItemId, x.CreatedAt });
            b.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskItemId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<UserNotification>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Kind).HasMaxLength(40);
            b.Property(x => x.Message).HasMaxLength(512);
            b.Property(x => x.DeduplicationKey).HasMaxLength(128);
            b.HasIndex(x => new { x.UserId, x.DeduplicationKey }).IsUnique();
            b.HasIndex(x => new { x.UserId, x.CreatedAt });
            b.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskItemId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
