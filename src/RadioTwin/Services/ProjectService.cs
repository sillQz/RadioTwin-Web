using System.IO;
using System.Text.Json;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class ProjectService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task SaveAsync(ProjectDocument document, string path)
    {
        await using var stream = File.Create(path);
        await SaveAsync(document,stream);
    }

    public async Task SaveAsync(ProjectDocument document,Stream stream,CancellationToken cancellationToken=default)
    {
        document.SavedAt=DateTime.UtcNow;
        if(stream.CanSeek)stream.SetLength(0);
        await JsonSerializer.SerializeAsync(stream,document,Options,cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public async Task<ProjectDocument> LoadAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        return await LoadAsync(stream);
    }

    public async Task<ProjectDocument> LoadAsync(Stream stream,CancellationToken cancellationToken=default)
    {
        var project = await JsonSerializer.DeserializeAsync<ProjectDocument>(stream, Options,cancellationToken)
                      ?? throw new InvalidDataException("Пустой файл проекта.");
        if (project.Format != "RadioTwinProject") throw new InvalidDataException("Неизвестный формат проекта.");
        return project;
    }
}
