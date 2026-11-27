using System;
using System.Collections.Generic;
using System.IO;

namespace Qingdu.Windows;

internal sealed record ReadingColor(string Label, string Hex)
{
    internal static IReadOnlyList<ReadingColor> Choices { get; } = Array.AsReadOnly(new[]
    {
        new ReadingColor("金色", "#D4AF37"), new ReadingColor("白色", "#FFFFFF"),
        new ReadingColor("黑色", "#202124"), new ReadingColor("灰色", "#A0A0A0"),
        new ReadingColor("护眼绿", "#7CBF88"), new ReadingColor("蓝色", "#82B1FF")
    });

    internal static ReadingColor Resolve(string? hex)
    {
        foreach (var color in Choices)
            if (color.Hex == hex) return color;
        return Choices[0];
    }
}

internal sealed class ReaderPreferences
{
    private const string ColorFile = "text-color.txt";
    private const string PassthroughFile = "mouse-passthrough.txt";
    private readonly string directory;
    internal ReadingColor TextColor { get; private set; }
    internal bool MousePassthrough { get; private set; }
    internal bool ColorLoadFailed { get; }
    internal bool MousePassthroughLoadFailed { get; }

    internal ReaderPreferences(string directory)
    {
        this.directory = directory;
        TextColor = ReadingColor.Resolve(Read(ColorFile, out bool colorFailed));
        MousePassthrough = Read(PassthroughFile, out bool passthroughFailed) == "true";
        ColorLoadFailed = colorFailed;
        MousePassthroughLoadFailed = passthroughFailed;
    }

    private string? Read(string file, out bool failed)
    {
        failed = false;
        try { return File.ReadAllText(Path.Combine(directory, file)).Trim(); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed = true; }
        return null;
    }

    internal void SaveTextColor(ReadingColor color)
    {
        color = ReadingColor.Resolve(color.Hex);
        Save(ColorFile, color.Hex);
        TextColor = color;
    }

    internal void SaveMousePassthrough(bool enabled)
    {
        Save(PassthroughFile, enabled ? "true" : "false");
        MousePassthrough = enabled;
    }

    private void Save(string file, string value)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, file);
        string pendingPath = path + "." + Guid.NewGuid().ToString("N") + ".pending";
        File.WriteAllText(pendingPath, value);
        File.Move(pendingPath, path, overwrite: true);
    }
}
