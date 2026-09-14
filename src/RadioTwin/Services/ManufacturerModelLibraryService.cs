using System.Text.RegularExpressions;
using System.IO;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class ManufacturerModelLibraryService
{
    private static readonly Regex ModelName=new(@"(?im)^\s*\.(?:model|subckt)\s+(?<name>\S+)",RegexOptions.Compiled);

    public async Task<ManufacturerModelEntry> ImportAsync(string path,CancellationToken cancellationToken=default)
    {
        var extension=Path.GetExtension(path).ToLowerInvariant();
        if(extension is ".step" or ".stp")return new ManufacturerModelEntry{Name=Path.GetFileNameWithoutExtension(path),StepModelPath=path,SourceFile=path};
        var text=await File.ReadAllTextAsync(path,cancellationToken);var match=ModelName.Match(text);
        if(!match.Success)throw new InvalidDataException("Не найдены директивы .MODEL или .SUBCKT.");
        return new ManufacturerModelEntry{Name=match.Groups["name"].Value,SpiceModelName=match.Groups["name"].Value,SpiceText=text,SourceFile=path};
    }

    public static void Attach(ManufacturerModelEntry model,ElectronicPartDefinition part)
    {
        if(!string.IsNullOrWhiteSpace(model.SpiceModelName))part.SpiceModel=model.SpiceModelName;
        if(!string.IsNullOrWhiteSpace(model.StepModelPath))part.Model3DPath=model.StepModelPath;
        if(string.IsNullOrWhiteSpace(model.PartNumber))model.PartNumber=part.ManufacturerPartNumber;
        if(string.IsNullOrWhiteSpace(model.Manufacturer))model.Manufacturer=part.Manufacturer;
    }
}
