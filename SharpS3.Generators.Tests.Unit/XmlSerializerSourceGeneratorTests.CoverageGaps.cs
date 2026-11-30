namespace SharpS3.Generators.Tests.Unit;

using System.Linq;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

public partial class XmlSerializerSourceGeneratorTests
{
    [TestMethod]
    public void Generator_HandlesConstructorAttributesAndStringAndComplexCollections()
    {
        string source = @"
using System.Collections.Generic;
using System.Xml.Serialization;

namespace TestCoverage
{
    public class Child
    {
        public string Name { get; set; } = """";
    }

    [XmlRoot(""Root"")]
    [XmlInclude(typeof(Child))]
    public class Root
    {
        [XmlElement(""Names"")]
        public List<string> Names { get; set; } = new();

        [XmlElement(""Children"")]
        public List<Child> Children { get; set; } = new();
    }
}
";
        var (outputCompilation, generatedTrees, diagnostics) = RunGenerator(source, includeSharpS3Reference: true);

        diagnostics.Should().BeEmpty();
        outputCompilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Should().BeEmpty();
        string serializer = generatedTrees
            .Single(tree => tree.FilePath.EndsWith("S3XmlGeneratedSerializer.g.cs"))
            .ToString();
        serializer.Should().Contain("WriteElementString(\"Names\", item)");
        serializer.Should().Contain("result.Names.Add(reader.ReadElementContentAsString())");
        serializer.Should().Contain("Write_Child(writer, item");
        serializer.Should().Contain("result.Children.Add(Read_Child(reader))");
    }
}
