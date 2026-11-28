using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        public DbSet<Users> Users => Set<Users>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Users>(entity =>
            {
                entity.ToTable("Users");

                entity.HasKey(x => x.Users_Id);

                entity.Property(x => x.Users_Id).HasColumnName("Users_Id");

                entity.Property(x => x.Username).HasColumnName("Username").IsRequired();

                entity.Property(x => x.Email).HasColumnName("Email").IsRequired();

                entity.Property(x => x.AvataPath).HasColumnName("AvataPath");

            });
        }
    }
}