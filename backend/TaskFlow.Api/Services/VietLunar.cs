namespace TaskFlow.Api.Services;

/// <summary>
/// Đổi ngày dương ↔ âm lịch Việt Nam (múi giờ +7), theo thuật toán của Hồ Ngọc Đức.
/// Không dùng ChineseLunisolarCalendar của .NET: lịch Trung Quốc (+8) có năm lệch, vd. Tết 2030 ở Việt Nam là 02/02, Trung Quốc là 03/02.
/// </summary>
public static class VietLunar
{
    private const int Jd0 = 1721426;                 // ngày Julius của 01/01/0001
    private const double Epoch = 2415021.076998695, Synodic = 29.530588853, Rad = Math.PI / 180, Zone = 7.0 / 24;

    private static readonly string[] Can = { "Giáp", "Ất", "Bính", "Đinh", "Mậu", "Kỷ", "Canh", "Tân", "Nhâm", "Quý" };
    private static readonly (string Chi, string Animal)[] Chi =
    {
        ("Tý", "chuột"), ("Sửu", "trâu"), ("Dần", "hổ"), ("Mão", "mèo"), ("Thìn", "rồng"), ("Tỵ", "rắn"),
        ("Ngọ", "ngựa"), ("Mùi", "dê"), ("Thân", "khỉ"), ("Dậu", "gà"), ("Tuất", "chó"), ("Hợi", "lợn"),
    };

    /// <summary>"Bính Ngọ" cho năm 2026.</summary>
    public static string YearName(int year) => $"{Can[(year + 6) % 10]} {Chi[(year + 8) % 12].Chi}";
    public static string Animal(int year) => Chi[(year + 8) % 12].Animal;

    public static (int Day, int Month, int Year, bool Leap) FromSolar(DateOnly date)
    {
        var jd = date.DayNumber + Jd0;
        // k ước lượng theo tháng trung bình, trăng non thật có thể lệch một ngày: lùi tới lần trăng non không sau ngày này
        var k = (int)Math.Floor((jd - Epoch) / Synodic) + 1;
        var start = NewMoon(k);
        while (start > jd) start = NewMoon(--k);
        int a11 = Month11(date.Year), b11 = a11, year = date.Year;
        if (a11 >= start) a11 = Month11(date.Year - 1);
        else { year++; b11 = Month11(date.Year + 1); }
        var diff = (start - a11) / 29;
        var month = diff + 11;
        var leap = false;
        if (b11 - a11 > 365 && LeapOffset(a11) is var off && diff >= off)
        {
            month = diff + 10;
            leap = diff == off;
        }
        if (month > 12) month -= 12;
        if (month >= 11 && diff < 4) year--;
        return (jd - start + 1, month, year, leap);
    }

    /// <summary>Ngày dương của một ngày âm (tháng thường, không phải tháng nhuận); null nếu tháng đó không có ngày này.</summary>
    public static DateOnly? ToSolar(int day, int month, int year)
    {
        if (month is < 1 or > 12 || day is < 1 or > 30) return null;
        var (a11, b11) = month < 11 ? (Month11(year - 1), Month11(year)) : (Month11(year), Month11(year + 1));
        var k = (int)Math.Floor(0.5 + (a11 - Epoch) / Synodic);
        var off = (month + 1) % 12;                  // tháng 11 = 0, tháng 12 = 1, tháng Giêng = 2…
        if (b11 - a11 > 365 && off >= LeapOffset(a11)) off++;
        var date = DateOnly.FromDayNumber(NewMoon(k + off) + day - 1 - Jd0);
        return FromSolar(date) is var back && back.Day == day && back.Month == month ? date : null;
    }

    private static int Month11(int year)
    {
        var k = (int)Math.Floor((new DateOnly(year, 12, 31).DayNumber + Jd0 - 2415021) / Synodic);
        var nm = NewMoon(k);
        return SunSector(nm) >= 9 ? NewMoon(k - 1) : nm;
    }

    private static int LeapOffset(int a11)
    {
        var k = (int)Math.Floor((a11 - Epoch) / Synodic + 0.5);
        int i = 1, arc = SunSector(NewMoon(k + 1)), last;
        do { last = arc; i++; arc = SunSector(NewMoon(k + i)); } while (arc != last && i < 14);
        return i - 1;
    }

    /// <summary>Ngày (giờ Việt Nam) của lần trăng non thứ k tính từ 01/01/1900.</summary>
    private static int NewMoon(int k)
    {
        double t = k / 1236.85, t2 = t * t, t3 = t2 * t;
        double S(double degrees) => Math.Sin(degrees * Rad);
        var jd = 2415020.75933 + 29.53058868 * k + 0.0001178 * t2 - 0.000000155 * t3 + 0.00033 * S(166.56 + 132.87 * t - 0.009173 * t2);
        var m = 359.2242 + 29.10535608 * k - 0.0000333 * t2 - 0.00000347 * t3;
        var mp = 306.0253 + 385.81691806 * k + 0.0107306 * t2 + 0.00001236 * t3;
        var f = 21.2964 + 390.67050646 * k - 0.0016528 * t2 - 0.00000239 * t3;
        var c = (0.1734 - 0.000393 * t) * S(m) + 0.0021 * S(2 * m) - 0.4068 * S(mp) + 0.0161 * S(2 * mp) - 0.0004 * S(3 * mp)
              + 0.0104 * S(2 * f) - 0.0051 * S(m + mp) - 0.0074 * S(m - mp) + 0.0004 * S(2 * f + m) - 0.0004 * S(2 * f - m)
              - 0.0006 * S(2 * f + mp) + 0.0010 * S(2 * f - mp) + 0.0005 * S(2 * mp + m);
        var delta = t < -11 ? 0.001 + 0.000839 * t + 0.0002261 * t2 - 0.00000845 * t3 - 0.000000081 * t * t3
            : -0.000278 + 0.000265 * t + 0.000262 * t2;
        return (int)Math.Floor(jd + c - delta + 0.5 + Zone);
    }

    /// <summary>Kinh độ mặt trời lúc 0 giờ ngày đó, chia thành 12 cung (0–11): dùng để tìm tháng 11 và tháng nhuận.</summary>
    private static int SunSector(int jd)
    {
        double t = (jd - 2451545.5 - Zone) / 36525, t2 = t * t;
        var m = (357.52910 + 35999.05030 * t - 0.0001559 * t2 - 0.00000048 * t * t2) * Rad;
        var l = (280.46645 + 36000.76983 * t + 0.0003032 * t2) + (1.914600 - 0.004817 * t - 0.000014 * t2) * Math.Sin(m)
              + (0.019993 - 0.000101 * t) * Math.Sin(2 * m) + 0.000290 * Math.Sin(3 * m);
        return (int)Math.Floor((l % 360 + 360) % 360 / 30);
    }
}
