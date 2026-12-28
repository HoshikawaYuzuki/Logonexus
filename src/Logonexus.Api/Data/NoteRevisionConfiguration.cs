using Logonexus.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Logonexus.Api.Data;

public sealed class NoteRevisionConfiguration : IEntityTypeConfiguration<NoteRevision>
{
    public void Configure(EntityTypeBuilder<NoteRevision> b)
    {
        b.ToTable("NoteRevisions");
        b.HasKey(r => r.Id);
        b.HasIndex(r => new { r.NoteId, r.SavedAt });
        b.Property(r => r.Title).HasMaxLength(300);
        b.HasOne<Note>().WithMany().HasForeignKey(r => r.NoteId).OnDelete(DeleteBehavior.Cascade);
    }
}
