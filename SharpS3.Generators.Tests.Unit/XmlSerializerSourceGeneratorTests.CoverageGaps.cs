namespace SharpS3.Generators.Tests.Unit;

using System.Collections.Immutable;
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

    [TestMethod]
    public void Generator_ShouldHandleDuplicatePropertyNameAcrossInheritance()
    {
        string source = @"
using System.Xml.Serialization;

namespace SharpS3.Models
{
    public class BaseItem
    {
        public string Name { get; set; } = """";
    }

    [XmlRoot(""DerivedItem"")]
    public class DerivedItem : BaseItem
    {
        public new string Name { get; set; } = """";
    }
}
";
        var (_, generatedTrees, diagnostics) = RunGenerator(source, includeSharpS3Reference: false);

        diagnostics.Should().BeEmpty();
        var serializer = generatedTrees
            .Single(tree => tree.FilePath.EndsWith("S3XmlGeneratedSerializer.g.cs"))
            .ToString();
        serializer.Should().Contain("Write_DerivedItem");
        serializer.Should().Contain("Read_DerivedItem");
    }

    [TestMethod]
    public void Generator_Execute_HandlesTypeWithNonNoneSpecialType()
    {
        // System.String is a class whose SpecialType is not None, which exercises
        // the SpecialType == SpecialType.None branch in the type discovery loop.
        string source = "public class UnusedModel { }";
        var compilation = CreateCompilation(source);
        var stringSymbol = compilation.GetTypeByMetadataName("System.String")!;
        var (models, enums) = XmlSerializerSourceGenerator.CollectModelsAndEnums(compilation, ImmutableArray.Create(stringSymbol));

        models.Should().BeEmpty();
        enums.Should().BeEmpty();
    }

    [TestMethod]
    public void Generator_HandlesNullAttributeValues()
    {
        string source = @"
using System.Xml.Serialization;

namespace SharpS3.Models
{
    [XmlRoot(null, ElementName = null, Namespace = null)]
    public class NullAttrsModel
    {
        [XmlElement(ElementName = null)]
        public string? NamedNull { get; set; }

        [XmlElement(null)]
        public string? CtorNull { get; set; }

        // Constructor argument that is present but not a string
        [XmlElement(typeof(string))]
        public string? TypeCtor { get; set; }
    }
}
";
        var (_, generatedTrees, diagnostics) = RunGenerator(source, includeSharpS3Reference: false);

        diagnostics.Should().BeEmpty();
        var serializer = generatedTrees
            .Single(tree => tree.FilePath.EndsWith("S3XmlGeneratedSerializer.g.cs"))
            .ToString();
        serializer.Should().Contain("Write_NullAttrsModel");
        serializer.Should().Contain("Read_NullAttrsModel");
    }

    [TestMethod]
    public void Generator_CollectModelsAndEnums_DiscoversValidModel()
    {
        // A class with [XmlRoot] and a public parameterless constructor should be
        // added to modelsToGenerate (covers lines 87-89).
        string source = @"
using System.Xml.Serialization;

namespace TestDiscovery
{
    [XmlRoot]
    public class ValidModel
    {
        public string Name { get; set; } = """";
    }
}";
        var compilation = CreateCompilation(source);
        var validModel = compilation.GetTypeByMetadataName("TestDiscovery.ValidModel")!;
        var (models, enums) = XmlSerializerSourceGenerator.CollectModelsAndEnums(compilation, ImmutableArray.Create(validModel));

        models.Should().Contain(validModel);
        enums.Should().BeEmpty();
    }

    [TestMethod]
    public void Generator_XmlInclude_AddsValidTypeToQueue()
    {
        // [XmlInclude] referencing a class that passes all checks should add it
        // to the models set and enqueue it (covers lines 110-112).
        string source = @"
using System.Xml.Serialization;

namespace TestXmlInclude
{
    public class ValidChild
    {
        public string Name { get; set; } = """";
    }

    [XmlRoot]
    [XmlInclude(typeof(ValidChild))]
    public class RootModel
    {
        public string Value { get; set; } = """";
    }
}";
        var (_, generatedTrees, diagnostics) = RunGenerator(source, includeSharpS3Reference: false);

        diagnostics.Should().BeEmpty();
        var serializer = generatedTrees
            .Single(tree => tree.FilePath.EndsWith("S3XmlGeneratedSerializer.g.cs"))
            .ToString();
        serializer.Should().Contain("Write_ValidChild");
        serializer.Should().Contain("Read_ValidChild");
        serializer.Should().Contain("Write_RootModel");
        serializer.Should().Contain("Read_RootModel");
    }

    [TestMethod]
    public void Generator_EmptyEnum_UsesDefaultFallback()
    {
        // An enum with no constant members should fall back to default(TypeName)
        // in the generated parser (covers lines 291-292).
        string source = @"
using System.Xml.Serialization;

namespace TestEmptyEnum
{
    public enum EmptyEnum
    {
    }

    [XmlRoot]
    public class Container
    {
        public EmptyEnum Value { get; set; }
    }
}";
        var (_, generatedTrees, diagnostics) = RunGenerator(source, includeSharpS3Reference: false);

        diagnostics.Should().BeEmpty();
        var enumHelper = generatedTrees
            .First(tree => tree.FilePath.EndsWith("S3XmlEnumHelper.g.cs"))
            .ToString();
        enumHelper.Should().Contain("default(global::TestEmptyEnum.EmptyEnum)");
    }

    [TestMethod]
    public void Generator_XmlElement_ConstructorArgumentString()
    {
        // [XmlElement("CustomName")] with a string constructor argument should
        // set the tag from the constructor value (covers line 658).
        string source = @"
using System.Xml.Serialization;

namespace TestXmlElementCtor
{
    [XmlRoot]
    public class ModelWithCtorArg
    {
        [XmlElement(""CustomElementName"")]
        public string? MyProp { get; set; }
    }
}";
        var (_, generatedTrees, diagnostics) = RunGenerator(source, includeSharpS3Reference: false);

        diagnostics.Should().BeEmpty();
        var serializer = generatedTrees
            .Single(tree => tree.FilePath.EndsWith("S3XmlGeneratedSerializer.g.cs"))
            .ToString();
        serializer.Should().Contain("case \"CustomElementName\":");
    }

    [TestMethod]
    public void Generator_ListingTag_StringWriteUsesValVariable()
    {
        // A string property with a listing tag (e.g. "Key") should use the
        // val_ variable and WriteElementString overload (covers line 557).
        string source = @"
using System.Xml.Serialization;

namespace TestListingTag
{
    [XmlRoot]
    public class ModelWithListingTag
    {
        [XmlElement(""Key"")]
        public string? Key { get; set; }
    }
}";
        var (_, generatedTrees, diagnostics) = RunGenerator(source, includeSharpS3Reference: false);

        diagnostics.Should().BeEmpty();
        var serializer = generatedTrees
            .Single(tree => tree.FilePath.EndsWith("S3XmlGeneratedSerializer.g.cs"))
            .ToString();
        serializer.Should().Contain("string val_Key");
        serializer.Should().Contain("writer.WriteElementString(\"Key\", val_Key)");
    }
}
