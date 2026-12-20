using Ticket.Shared.Entities;
using Microsoft.EntityFrameworkCore;

namespace Ticket.Shared.Data;

public static class DatabaseSeeder
{
    public static async Task SeedAsync(TicketingDbContext db, CancellationToken cancellationToken = default)
    {
        await db.Database.EnsureCreatedAsync(cancellationToken);

        if (!await db.Users.AnyAsync(cancellationToken))
        {
            var users = new List<User>
            {
                new()
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111101"),
                    FullName = "Nguyễn Văn An",
                    Email = "an.nv@ictu.edu.vn",
                    PhoneNumber = "0912345101"
                },
                new()
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111102"),
                    FullName = "Trần Thị Bình",
                    Email = "binh.tt@ictu.edu.vn",
                    PhoneNumber = "0912345102"
                },
                new()
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111103"),
                    FullName = "Lê Hoàng Cường",
                    Email = "cuong.lh@ictu.edu.vn",
                    PhoneNumber = "0912345103"
                }
            };

            await db.Users.AddRangeAsync(users, cancellationToken);
        }

        if (!await db.Events.AnyAsync(cancellationToken))
        {
            var baseDate = new DateTimeOffset(2027, 1, 15, 19, 0, 0, TimeSpan.FromHours(7));

            var events = new List<Event>
            {
                new()
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222201"),
                    Title = "Vietnam Cloud & Distributed Systems Summit",
                    Venue = "Trung tâm Hội nghị Quốc gia, Hà Nội",
                    EventDate = baseDate,
                    Category = "Hội thảo công nghệ",
                    Description = "Hội thảo chuyên sâu về hệ thống phân tán, RabbitMQ, Microservices và Cloud Native.",
                    TotalTickets = 50,
                    AvailableTickets = 50,
                    Price = 250000
                },
                new()
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222202"),
                    Title = "Đêm nhạc Acoustic Mùa Đông",
                    Venue = "Nhà hát Lớn Thái Nguyên",
                    EventDate = baseDate.AddDays(5),
                    Category = "Âm nhạc",
                    Description = "Đêm nhạc Acoustic kết hợp giao lưu ban nhạc sinh viên.",
                    TotalTickets = 20,
                    AvailableTickets = 20,
                    Price = 150000
                },
                new()
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222203"),
                    Title = "Workshop .NET 10 & Kiến trúc Hướng Sự Kiện",
                    Venue = "Hội trường A1 - ĐH CNTT & TT",
                    EventDate = baseDate.AddDays(10),
                    Category = "Workshop",
                    Description = "Thực hành xây dựng Minimal API và Worker Service với .NET 10 và RabbitMQ.",
                    TotalTickets = 15,
                    AvailableTickets = 15,
                    Price = 0
                },
                new()
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222204"),
                    Title = "Live Concert: Đêm Ánh Sáng (Vé cuối)",
                    Venue = "Sân vận động Mỹ Đình, Hà Nội",
                    EventDate = baseDate.AddDays(15),
                    Category = "Concert",
                    Description = "Sự kiện âm nhạc quy mô lớn — chỉ còn đúng 1 vé cuối cùng để kiểm tra tranh chấp đặt vé.",
                    TotalTickets = 100,
                    AvailableTickets = 1,
                    Price = 500000
                },
                new()
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222205"),
                    Title = "Tech Expo AI & Robotics (Đã hết vé)",
                    Venue = "SECC Quận 7, TP.HCM",
                    EventDate = baseDate.AddDays(20),
                    Category = "Triển lãm",
                    Description = "Triển lãm công nghệ AI & Robotics đã bán hết vé để kiểm tra kịch bản từ chối.",
                    TotalTickets = 30,
                    AvailableTickets = 0,
                    Price = 120000
                }
            };

            await db.Events.AddRangeAsync(events, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
