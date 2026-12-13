namespace TaskFlow.Api.Models;

public class FileItem
{
    public int FileId { get; set; }             
    public string FileName { get; set; } = default!;
    public string? FilePath { get; set; }
}
