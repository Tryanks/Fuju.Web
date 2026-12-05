using System.Text.Json;
using Fuju;
using Fuju.Platform;

namespace Tryanks.Fuju.NativeWeb.Tests.Platform;

[TestClass]
public sealed class FilePickerOptionsTests
{
    [TestMethod]
    public void TypesBecomeFileSystemAccessApiOptionsTheBrowserAccepts()
    {
        FileType[] types =
        [
            FileType.Images,
            new FileType("Archives", "tar.gz", ".zip", "averyveryverylongextension", "bad ext"),
            new FileType("Odd") { MediaTypes = ["not a type", "text/x-odd"] },
        ];
        using JsonDocument open = JsonDocument.Parse(NativeWebFilePickerOptions.Json(FilePickerRequest.Create(FilePickerKind.Open, allowsMultiple: true, types: types)));
        JsonElement root = open.RootElement;
        Assert.IsTrue(root.GetProperty("multiple").GetBoolean());
        Assert.IsTrue(root.GetProperty("excludeAcceptAllOption").GetBoolean());
        JsonElement[] entries = [.. root.GetProperty("types").EnumerateArray()];
        Assert.HasCount(3, entries);

        Assert.AreEqual("Images", entries[0].GetProperty("description").GetString());
        string[] imageExtensions = [.. entries[0].GetProperty("accept").GetProperty("image/*").EnumerateArray().Select(e => e.GetString()!)];
        CollectionAssert.Contains(imageExtensions, ".png");

        string[] archive = [.. entries[1].GetProperty("accept").GetProperty("*/*").EnumerateArray().Select(e => e.GetString()!)];
        CollectionAssert.AreEqual(new[] { ".tar.gz", ".zip" }, archive);

        JsonProperty[] odd = [.. entries[2].GetProperty("accept").EnumerateObject()];
        Assert.HasCount(1, odd);
        Assert.AreEqual("text/x-odd", odd[0].Name);

        using JsonDocument save = JsonDocument.Parse(NativeWebFilePickerOptions.Json(FilePickerRequest.Create(FilePickerKind.Save, types: [FileType.Text, FileType.AnyFile], suggestedName: "Notes.txt")));
        Assert.AreEqual("Notes.txt", save.RootElement.GetProperty("suggestedName").GetString());
        Assert.IsFalse(save.RootElement.GetProperty("excludeAcceptAllOption").GetBoolean());
        Assert.IsFalse(save.RootElement.TryGetProperty("multiple", out _));

        using JsonDocument folder = JsonDocument.Parse(NativeWebFilePickerOptions.Json(FilePickerRequest.Create(FilePickerKind.Folder)));
        Assert.AreEqual("readwrite", folder.RootElement.GetProperty("mode").GetString());
        Assert.IsFalse(folder.RootElement.TryGetProperty("types", out _));
    }

    [TestMethod]
    public void TypesBecomeTheAcceptOfAFileInput()
    {
        Assert.AreEqual(".txt,text/plain,.md", NativeWebFilePickerOptions.Accept([FileType.Text, new FileType("Markdown", "md")]));
        Assert.AreEqual("", NativeWebFilePickerOptions.Accept([FileType.Text, FileType.AnyFile]));
        Assert.AreEqual("", NativeWebFilePickerOptions.Accept([]));
    }
}
