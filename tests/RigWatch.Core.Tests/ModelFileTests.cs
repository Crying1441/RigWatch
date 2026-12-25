using System.Text.Json;
using RigWatch.Core.Sessions;
using Xunit;

namespace RigWatch.Core.Tests;

public sealed class ModelFileTests
{
    [Fact]
    public void LmStudio_index_maps_ids_to_files_and_folders()
    {
        var paths = ModelFiles.ParseLmStudioIndex(JsonDocument.Parse("""
            {"models":[
              {"defaultIdentifier":"qwen/qwen3.5-9b","entryPoint":{"absPath":"D:/Models/a/b.gguf"},"concreteModelDirAbsolutePath":"D:/Models/a"},
              {"defaultIdentifier":"bge","entryPoint":null,"concreteModelDirAbsolutePath":"C:/hub/bge"},
              {"displayName":"no id"}]}
            """).RootElement);
        Assert.Equal(2, paths.Count);
        Assert.Equal(@"D:\Models\a\b.gguf", paths["qwen/qwen3.5-9b"]);
        Assert.Equal(@"C:\hub\bge", paths["bge"]);
        Assert.Empty(ModelFiles.ParseLmStudioIndex(JsonDocument.Parse("""{"models":"changed"}""").RootElement));
    }

    [Theory]
    [InlineData("qwen3:8b", @"registry.ollama.ai\library\qwen3\8b")]
    [InlineData("qwen3", @"registry.ollama.ai\library\qwen3\latest")]
    [InlineData("someone/tuned:q4", @"registry.ollama.ai\someone\tuned\q4")]
    [InlineData("hf.co/org/repo:Q4_K_M", @"hf.co\org\repo\Q4_K_M")]
    public void Ollama_manifest_names_the_file(string model, string manifest)
    {
        var dir = Directory.CreateTempSubdirectory("rigwatch-test");
        try
        {
            var file = Path.Combine(dir.FullName, "manifests", manifest);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, """
                {"layers":[{"mediaType":"application/vnd.ollama.image.license","digest":"sha256:11"},
                           {"mediaType":"application/vnd.ollama.image.model","digest":"sha256:22"}]}
                """);
            Assert.Null(ModelFiles.OllamaFile(dir.FullName, model)); // weights missing
            var blob = Path.Combine(dir.CreateSubdirectory("blobs").FullName, "sha256-22");
            File.WriteAllText(blob, "");
            Assert.Equal(blob, ModelFiles.OllamaFile(dir.FullName, model));
            Assert.Null(ModelFiles.OllamaFile(dir.FullName, "../../x:y"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
