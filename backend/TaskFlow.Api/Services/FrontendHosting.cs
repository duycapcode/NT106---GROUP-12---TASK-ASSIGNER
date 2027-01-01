using Microsoft.Extensions.FileProviders;

namespace TaskFlow.Api.Services;

/// <summary>
/// Máy chủ chung: backend phục vụ luôn giao diện đã build (frontend/dist), để trình duyệt hay
/// app desktop chỉ cần mở http://địa-chỉ-máy-chủ:7000. Thư mục lấy từ "Frontend:Dist"
/// (mặc định ../../frontend/dist tính từ thư mục backend). Chưa build thì bỏ qua, như cũ.
/// </summary>
public static class FrontendHosting
{
    public static WebApplication UseTaskFlowFrontend(this WebApplication app)
    {
        var configured = app.Configuration["Frontend:Dist"];
        var dist = Path.GetFullPath(string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(app.Environment.ContentRootPath, "..", "..", "frontend", "dist")
            : configured);
        if (!File.Exists(Path.Combine(dist, "index.html")))
        {
            app.Logger.LogInformation("Chưa có giao diện đã build ở {Dist}: chỉ chạy API.", dist);
            return app;
        }

        var files = new PhysicalFileProvider(dist);
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        // Đường dẫn của Vue Router (/team/12/21, /tasks…) trả về index.html; /api và /hubs giữ nguyên
        app.MapFallback(async ctx =>
        {
            var path = ctx.Request.Path.Value ?? "";
            if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/hubs", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.SendFileAsync(files.GetFileInfo("index.html"));
        });
        app.Logger.LogInformation("Phục vụ giao diện từ {Dist}", dist);
        return app;
    }
}
