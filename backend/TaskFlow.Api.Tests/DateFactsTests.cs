using System.Globalization;
using TaskFlow.Api.Controllers;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

/// <summary>Số liệu ngày tháng tính sẵn cho AI: thử thật thì AI đoán sai lịch âm, giỗ Tổ, thứ của ngày cũ.</summary>
public class DateFactsTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);   // thứ Hai
    private static DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string For(string q) => DateFacts.For(q, Today);

    [Theory]
    // Năm lịch Việt Nam lệch lịch Trung Quốc: 1985, 2007, 2030
    [InlineData(1985, "1985-01-21")]
    [InlineData(2007, "2007-02-17")]
    [InlineData(2030, "2030-02-02")]
    [InlineData(2024, "2024-02-10")]
    [InlineData(2025, "2025-01-29")]
    [InlineData(2026, "2026-02-17")]
    [InlineData(2027, "2027-02-06")]
    public void Mung_1_Tet_theo_lich_Viet_Nam(int year, string solar) => Assert.Equal(D(solar), VietLunar.ToSolar(1, 1, year));

    [Fact]
    public void Am_duong_doi_qua_doi_lai_khop()
    {
        var bad = new List<string>();
        for (var d = new DateOnly(1950, 1, 1); d.Year < 2060; d = d.AddDays(1))
        {
            var (day, month, year, leap) = VietLunar.FromSolar(d);
            Assert.InRange(day, 1, 30);
            if (!leap && VietLunar.ToSolar(day, month, year) != d) bad.Add($"{d:yyyy-MM-dd} = {day}/{month}/{year}");
        }
        Assert.True(bad.Count == 0, $"{bad.Count}: {string.Join(", ", bad.Take(5))}");
    }

    [Fact]
    public void Am_lich_khop_lich_co_san_cua_NET_tru_vai_ngay_lech_mui_gio()
    {
        var cn = new ChineseLunisolarCalendar();
        int total = 0, same = 0;
        for (var d = new DateOnly(2000, 1, 1); d.Year < 2050; d = d.AddDays(1), total++)
            if (cn.GetDayOfMonth(d.ToDateTime(default)) == VietLunar.FromSolar(d).Day) same++;
        Assert.True(same > total * 0.94, $"{same}/{total}");
    }

    [Fact]
    public void Thang_nhuan() => Assert.Equal((1, 6, 2025, true), VietLunar.FromSolar(D("2025-07-25")));

    [Theory]
    [InlineData("ngày 20/1 là thứ mấy", "thứ Tư, 20/01/2027, còn 23 ngày")]
    [InlineData("20 tháng 1 thứ mấy", "thứ Tư, 20/01/2027")]
    [InlineData("ngày 20 là thứ mấy", "thứ Tư, 20/01/2027")]
    [InlineData("ngày 5 tháng sau là thứ mấy", "thứ Ba, 05/01/2027")]
    [InlineData("2/9/1945 là thứ mấy", "Chủ nhật, 02/09/1945")]
    [InlineData("100 ngày nữa là ngày mấy", "thứ Tư, 07/04/2027")]
    [InlineData("hai tuần nữa là ngày bao nhiêu", "thứ Hai, 11/01/2027")]
    [InlineData("3 ngày trước là thứ mấy", "thứ Sáu, 25/12/2026, đã qua 3 ngày")]
    [InlineData("1 tháng nữa là ngày mấy", "thứ Năm, 28/01/2027")]
    [InlineData("5 ngày làm việc nữa là ngày nào", "thứ Hai, 04/01/2027")]
    [InlineData("thứ 6 tuần sau là ngày mấy", "thứ Sáu, 08/01/2027")]
    [InlineData("thứ sáu này ngày mấy", "thứ Sáu, 01/01/2027")]
    [InlineData("thứ tư tuần trước là ngày mấy", "thứ Tư, 23/12/2026")]
    [InlineData("chủ nhật tuần này là ngày mấy", "Chủ nhật, 03/01/2027")]
    [InlineData("cuối tháng sau là thứ mấy", "Chủ nhật, 31/01/2027")]
    [InlineData("10 ngày sau 5/1 là ngày nào", "thứ Sáu, 15/01/2027")]
    [InlineData("3 ngày trước Tết là thứ mấy", "thứ Tư, 03/02/2027")]
    [InlineData("còn bao nhiêu ngày nữa đến 15/3", "còn 77 ngày (11 tuần 0 ngày; 2 tháng 15 ngày")]
    [InlineData("mùng 3 tết là ngày nào", "thứ Hai, 08/02/2027")]
    [InlineData("rằm tháng giêng là ngày nào", "thứ Bảy, 20/02/2027")]
    [InlineData("giỗ tổ hùng vương năm sau thứ mấy", "thứ Sáu, 16/04/2027")]
    [InlineData("trung thu năm sau là ngày nào", "thứ Tư, 15/09/2027")]
    [InlineData("tết 2030 là ngày nào", "thứ Bảy, 02/02/2030")]
    [InlineData("15/8 âm lịch là ngày mấy dương", "thứ Tư, 15/09/2027")]
    [InlineData("giao thừa là ngày nào", "thứ Sáu, 05/02/2027")]
    [InlineData("noel là ngày nào", "25/12/2027")]
    [InlineData("30/4 là ngày gì", "Giải phóng miền Nam")]
    [InlineData("từ 5/1 đến 20/2 là bao nhiêu ngày", "46 ngày (tính cả ngày đầu và ngày cuối: 47")]
    [InlineData("từ 1/12 đến nay bao nhiêu ngày", "27 ngày (tính cả ngày đầu và ngày cuối: 28")]
    [InlineData("từ 28/12 đến 4/1 có mấy ngày làm việc", "6 ngày làm việc")]
    [InlineData("tháng 2 năm 2028 có bao nhiêu ngày", "Tháng 02/2028: 29 ngày")]
    [InlineData("tháng 2/2027 có mấy ngày chủ nhật", "4 Chủ nhật: 07/02, 14/02, 21/02, 28/02")]
    [InlineData("năm 2028 có nhuận không", "Năm 2028: năm nhuận, 366 ngày")]
    [InlineData("năm sau là năm con gì", "Đinh Mùi (con dê)")]
    [InlineData("tuần sau từ ngày nào đến ngày nào", "Tuần sau: thứ Hai 04/01/2027 – Chủ nhật 10/01/2027")]
    [InlineData("bắt đầu từ 4/1 và làm trong 10 ngày làm việc thì xong ngày nào", "ngày thứ nhất, thì ngày cuối là: thứ Sáu, 15/01/2027")]
    [InlineData("học từ 4/1 kéo dài 2 tuần thì hết ngày nào", "ngày thứ nhất, thì ngày cuối là: Chủ nhật, 17/01/2027")]
    [InlineData("sắp tới có ngày lễ nào", "01/01/2027 (thứ Sáu) Tết Dương lịch")]
    public void Tinh_san_ngay_nhac_trong_cau_hoi(string q, string expected) => Assert.Contains(expected, For(q));

    [Theory]
    [InlineData("ngày 31/2 là thứ mấy")]
    [InlineData("99/99 là gì")]
    [InlineData("99999999999 ngày nữa là ngày mấy")]
    [InlineData("9999 năm nữa là ngày mấy")]
    [InlineData("năm 9999 có nhuận không, 31/12/9999 thứ mấy")]
    [InlineData("1/1/0001")]
    [InlineData("")]
    public void Ngay_khong_co_that_thi_khong_loi(string q) => Assert.NotNull(For(q));

    [Fact]
    public void Ngay_khong_ton_tai_bao_ro() => Assert.Contains("31/2 không có trong lịch", For("ngày 31/2 là thứ mấy"));

    [Fact]
    public void Dong_dau_luon_co_hom_nay_am_lich_va_tuan()
    {
        var s = For("chào bạn");
        Assert.Contains("Hôm nay: thứ Hai, 28/12/2026", s);
        Assert.Contains("âm lịch 20/11 năm Bính Ngọ", s);
        Assert.Contains("tuần 53 của năm 2026", s);
        Assert.Equal(2, s.Split('\n').Length);   // câu không hỏi ngày thì không kèm thêm dòng nào
    }

    [Fact]
    public void Loi_dan_tro_ly_ca_nhan_co_so_lieu_ngay()
    {
        var p = AssistantController.BuildSystemPrompt("", Today.ToDateTime(default), "An", "giỗ tổ năm sau thứ mấy");
        Assert.Contains("thứ Sáu, 16/04/2027", p);
    }

    // Câu hỏi lịch sử từng bị chặn vì "năm 1945 không có trong dữ liệu"
    [Theory]
    [InlineData("Ngày Quốc khánh là 02/09/1945.", 0)]
    [InlineData("Cách mạng tháng Tám năm 1945, ngày 19 tháng 8 năm 1945.", 0)]
    [InlineData("Hạn dời sang 15/01/2027.", 2)]
    [InlineData("Hạn dời sang 15/01.", 1)]
    public void Nam_lich_su_khong_bi_coi_la_bia(string answer, int issues) =>
        Assert.Equal(issues, PromptShield.Unsupported(answer, "Hôm nay: thứ Hai, 28/12/2026").Count);
}
