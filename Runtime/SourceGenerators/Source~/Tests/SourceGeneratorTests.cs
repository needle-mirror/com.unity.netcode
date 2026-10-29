using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Unity.Netcode.Generators;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Unity.Netcode.GeneratorTests
{
    // TODO: Add tests for GhostEnabledBits.
    // TODO: Add tests for types moved to SerializationStrategy.

    [TestFixture]
    class SourceGeneratorTests : BaseTest
    {
        static readonly int s_BaseKnownTypeCount = DefaultTypes.Registry.Length;
        static readonly int s_BaseKnownSubtypesCount = DefaultTypes.Registry.Count(e => e.SubType != 0);
        [Test]
        public void InnerNamespacesAreHandledCorrectly()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            namespace N1
            {
                public struct T1
                {
                    [GhostField] public int A;
                }
                namespace N2
                {
                    public struct T2
                    {
                        [GhostField] public int A;
                    }
                }
            }
            namespace N1.N2.N3
            {
                public struct T3
                {
                    [GhostField] public int A;
                }
            }";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var compilation = GeneratorTestHelpers.CreateCompilation(tree);
            var model = compilation.GetSymbolsWithName("T1").FirstOrDefault();
            Assert.IsNotNull(model);
            Assert.AreEqual("N1", Roslyn.Extensions.GetFullyQualifiedNamespace(model));
            Assert.AreEqual("N1.T1", Roslyn.Extensions.GetFullTypeName(model));
            model = compilation.GetSymbolsWithName("T2").FirstOrDefault();
            Assert.IsNotNull(model);
            Assert.AreEqual("N1.N2", Roslyn.Extensions.GetFullyQualifiedNamespace(model));
            Assert.AreEqual("N1.N2.T2", Roslyn.Extensions.GetFullTypeName(model));
            model = compilation.GetSymbolsWithName("T3").FirstOrDefault();
            Assert.IsNotNull(model);
            Assert.AreEqual("N1.N2.N3", Roslyn.Extensions.GetFullyQualifiedNamespace(model));
            Assert.AreEqual("N1.N2.N3.T3", Roslyn.Extensions.GetFullTypeName(model));
        }

        [Test]
        public void DeclaringTypePrependTypeName()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            public struct Outer
            {
                [GhostField] public int A;

                public struct Inner
                {
                    [GhostField] public int A;
                }
            }

            namespace T1.T2.T3
            {
                public struct Outer
                {
                    [GhostField] public int A;

                    public struct InnerWithNS
                    {
                        [GhostField] public int A;
                    }
                }
            }";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var compilation = GeneratorTestHelpers.CreateCompilation(tree);
            var model = compilation.GetSymbolsWithName("Inner").FirstOrDefault();
            Assert.IsNotNull(model);
            var fullTypeName = Roslyn.Extensions.GetFullTypeName(model);
            Assert.AreEqual("Outer+Inner", fullTypeName);
            model = compilation.GetSymbolsWithName("InnerWithNS").FirstOrDefault();
            Assert.IsNotNull(model);
            fullTypeName = Roslyn.Extensions.GetFullTypeName(model);
            Assert.AreEqual("T1.T2.T3.Outer+InnerWithNS", fullTypeName);
        }

        [Test]
        public void DifferentNamespacesSameClassName()
        {
            var testData = $@"
            using Unity.Entities;
            using Unity.Netcode;
            namespace Unity.SomeNamespace
            {{
                public struct PlayerInput : IInputComponentData
                {{
                    public int Horizontal;
                    public int Vertical;
                    public InputEvent Jump;
                }}
            }}
            namespace Unity.SomeDifferentNamespace
            {{
                public struct PlayerInput : IInputComponentData
                {{
                    public float SomeValue;
                }}
            }}

            public struct PlayerInput : IInputComponentData
            {{
                public int Horizontal;
                public int Vertical;
            }}
            ";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);

            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(3, walker.Receiver.Candidates.Count);

            // Should get input buffer struct (InputBufferData etc) and the command data (ICommandDataSerializer etc) generated from that
            // and the registration system with the empty variant registration data
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(7, results.GeneratedSources.Length, "Num generated files does not match");

            // Test copy of SourceGenerator_InputComponentData
            void TestOneInput(SyntaxTree bufferSourceData, SyntaxTree commandSourceData, int expectedFieldCount)
            {
                Assert.That(bufferSourceData.GetDiagnostics().Count(x => x.Severity == DiagnosticSeverity.Error), Is.EqualTo(0), bufferSourceData.GetDiagnostics().FirstOrDefault(x => x.Severity == DiagnosticSeverity.Error)?.GetMessage());
                Assert.That(commandSourceData.GetDiagnostics().Count(x => x.Severity == DiagnosticSeverity.Error), Is.EqualTo(0), commandSourceData.GetDiagnostics().FirstOrDefault(x => x.Severity == DiagnosticSeverity.Error)?.GetMessage());

                var inputBufferSyntax = bufferSourceData.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                    .FirstOrDefault(node => node.Identifier.ValueText.Contains("PlayerInputEventHelper"));
                Assert.IsNotNull(inputBufferSyntax);
                var commandSyntax = commandSourceData.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                    .FirstOrDefault(node => node.Identifier.ValueText.Contains("PlayerInputInputBufferDataSerializer"));
                Assert.IsNotNull(commandSyntax);

                // Verify the 3 variables are being serialized in the command serialize methods (normal one and baseline one)
                var commandSerializerSyntax = commandSourceData.GetRoot().DescendantNodes()
                    .OfType<MethodDeclarationSyntax>()
                    .Where(node => node.Identifier.ValueText == "Serialize");
                Assert.IsNotNull(commandSerializerSyntax);
                Assert.AreEqual(2, commandSerializerSyntax.Count());
                foreach (var serializerMethod in commandSerializerSyntax)
                    Assert.AreEqual(expectedFieldCount,
                        serializerMethod.GetText().Lines.Where((line => line.ToString().Contains("data."))).Count());
            }

            TestOneInput(results.GeneratedSources[0].SyntaxTree, results.GeneratedSources[1].SyntaxTree, 3);
            TestOneInput(results.GeneratedSources[2].SyntaxTree, results.GeneratedSources[3].SyntaxTree, 1);
            TestOneInput(results.GeneratedSources[4].SyntaxTree, results.GeneratedSources[5].SyntaxTree, 2);
        }

        [Test]
        public void SourceGenerator_PrimitiveTypes()
        {
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(TestDataSource.TestComponentsData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);
            //Check generated files match
            var resuls = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(2, resuls.GeneratedSources.Length, "Num generated files does not match");
            var outputTree = resuls.GeneratedSources[0].SyntaxTree;
            var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var expected = new[]
            {
                //byte
                ("uint", "EnumValue8"),
                //short
                ("int", "EnumValue16"),
                //nothing (default int)
                ("int", "EnumValue32"),
                //long
                ("long", "EnumValue64"),
                ("int", "IntValue"),
                ("uint", "UIntValue"),
                ("long", "LongValue"),
                ("ulong", "ULongValue"),
                ("int", "ShortValue"),
                ("uint", "UShortValue"),
                ("int", "SByteValue"),
                ("uint", "ByteValue"),
                ("uint", "BoolValue"),
                ("float", "FloatValue"),
                ("float", "InterpolatedFloat"),
                ("int", "QuantizedFloat"),
                ("int", "InterpolatedQuantizedFloat")
            };
            var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual(expected.Length, members.Length);
            for (int i = 0; i < expected.Length; ++i)
            {
                Assert.AreEqual(expected[i].Item1, (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text,
                    $"{i}");
                Assert.AreEqual(expected[i].Item2, members[i].Declaration.Variables[0].Identifier.Text);
            }
        }

        [Test]
        public void SourceGenerator_Mathematics()
        {
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(TestDataSource.MathematicsTestData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);

            //Check generated files match
            var resuls = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(2, resuls.GeneratedSources.Length, "Num generated files does not match");
            var outputTree = resuls.GeneratedSources[0].SyntaxTree;
            var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            //Each block generate 13 variables
            var numVariablePerBlock = 13;
            Assert.AreEqual(4 * numVariablePerBlock, members.Length);
            for (int i = 0; i < 2 * numVariablePerBlock; ++i)
            {
                Assert.AreEqual("float", (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            }

            for (int i = 2 * numVariablePerBlock; i < 4 * numVariablePerBlock; ++i)
            {
                Assert.AreEqual("int", (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            }

            var prefixes = new[] { "", "i", "q", "iq" };
            for (int i = 0, k = 0; i < 4; ++i, k += numVariablePerBlock)
            {
                Assert.AreEqual(prefixes[i] + "Float2Value_x", members[k + 0].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "Float2Value_y", members[k + 1].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "Float3Value_x", members[k + 2].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "Float3Value_y", members[k + 3].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "Float3Value_z", members[k + 4].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "Float4Value_x", members[k + 5].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "Float4Value_y", members[k + 6].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "Float4Value_z", members[k + 7].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "Float4Value_w", members[k + 8].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "QuaternionValue_x",
                    members[k + 9].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "QuaternionValue_y",
                    members[k + 10].Declaration.Variables[0].Identifier.Text);
                Assert.AreEqual(prefixes[i] + "QuaternionValue_z",
                    members[k + 11].Declaration.Variables[0].Identifier.Text);

                Assert.AreEqual(prefixes[i] + "QuaternionValue_w",
                    members[k + 12].Declaration.Variables[0].Identifier.Text);
            }
        }

        [Test]
        public void SourceGenerator_GenerateCorrectFiles()
        {
            const string testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            public struct TestComponent : IComponentData
            {
                [GhostField] public int x;
            }
            ";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);
            //Make a full pass: generate the code and write files to disk
            GeneratorTestHelpers.RunGeneratorsWithOptions(
                new Dictionary<string, string> { { GlobalOptions.WriteFilesToDisk, "1" } }, tree);
            Assert.That(Directory.EnumerateFiles(Path.Join(GeneratorTestHelpers.OutputFolder, GeneratorTestHelpers.GeneratedAssemblyName), "*TestComponentSerializer.cs").Count(), Is.GreaterThan(0));
            Assert.That(Directory.EnumerateFiles(Path.Join(GeneratorTestHelpers.OutputFolder, GeneratorTestHelpers.GeneratedAssemblyName), "GhostComponentSerializerCollection.cs").Count(), Is.GreaterThan(0));
        }

        [Test]
        public void SourceGenerator_NestedTypes()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            public struct MyTest
            {
                public struct Nested
                {
                    public float2 f;
                    public int a;
                    public long b;
                }
                public struct InnerComponent : IComponentData
                {
                    [GhostField] public float x;
                    [GhostField] public float y;
                    [GhostField] public Nested m;
                }
            }";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);

            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(2, results.GeneratedSources.Length, "Num generated files does not match");
            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var expected = new[]
            {
                ("float", "x"),
                ("float", "y"),
                ("float", "m_f_x"),
                ("float", "m_f_y"),
                ("int", "m_a"),
                ("long", "m_b"),
            };
            var maskBits = outputTree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>()
                .First(t => t.Declaration.Variables[0].Identifier.ValueText == "ChangeMaskBits");
            var equalsValueClauseSyntax = maskBits.Declaration.Variables[0].Initializer;
            Assert.IsNotNull(equalsValueClauseSyntax);
            Assert.AreEqual("5", equalsValueClauseSyntax!.Value.ToString());
            var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual(expected.Length, members.Length);
            for (int i = 0; i < expected.Length; ++i)
            {
                Assert.AreEqual(expected[i].Item1, (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text,
                    $"{i}");
                Assert.AreEqual(expected[i].Item2, members[i].Declaration.Variables[0].Identifier.Text);
            }
        }

        [Test]
        public void SourceGenerator_CompositeTemplates()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            public struct AllCompositeTemplates : IComponentData
            {
            [GhostField] public float2 f2;
            [GhostField] public float3 f3;
            [GhostField] public float4 f4;
            [GhostField] public quaternion q;
            }
            ";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var maskBits = outputTree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>()
                .First(t => t.Declaration.Variables[0].Identifier.ValueText == "ChangeMaskBits");
            Assert.IsNotNull(maskBits.Declaration.Variables[0].Initializer);
            Assert.AreEqual("4", maskBits.Declaration.Variables[0].Initializer?.Value.ToString());
        }

        [Test]
        public void SourceGenerator_Quantization()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            //Normally it would have 2 bits mask.
            //If used with aggregation will have one bit mask
            public struct MixedType
            {
                public int x;
                public float y;
            }
            public struct ComponentA : IComponentData
            {
                [GhostField(Quantization=1000)] public MixedType field;
            }";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var resuls = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0, resuls.Diagnostics.Count(d=>d.Severity == DiagnosticSeverity.Error));
        }


        [Test]
        public void SourceGenerator_CompositeFlags()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            //Normally it would have 2 bits mask.
            //If used with aggregation will have one bit mask
            public struct TwoFieldStruct
            {
                public float x; //1bit
                public float y; //1bit
            }
            //not mask or bits
            public struct EmptyStruct
            {
            }
            //float2 uses 1bits mask, float 1 bit total 2 bits
            //by setting composite (outside) we expect the whole struct takes 1 bit
            public struct InnerCompositeStruct
            {
                public float2 f; //1bit always
                public int g; //1bit
                public TwoFieldStruct tf; //2bits
                [GhostField(Composite=true) public TwoFieldStruct ctf; //1bit
            }

            public struct ComponentA : IComponentData
            {
                [GhostField] public EmptyStruct e;  //0 bit
                [GhostField(Composite=true)] public InnerCompositeStruct a; //1bit
                [GhostField(Composite=true)] public TwoFieldStruct b; //1bit
            }
            public struct ComponentB : IComponentData
            {
                [GhostField] public EmptyStruct e; //0 bit
                [GhostField(Composite=false)] public InnerCompositeStruct a; //5bit (because composite cannot affect float2)
                [GhostField(Composite=false)] public TwoFieldStruct b; //2bit
            }";

            LogAssert.Expect(LogType.Error, new Regex(".*ComponentA\\.e.*Types must have either valid \\[GhostField\\] attributes, or a \\[GhostEnabledBit\\].*"));
            LogAssert.Expect(LogType.Error, new Regex(".*ComponentB\\.e.*Types must have either valid \\[GhostField\\] attributes, or a \\[GhostEnabledBit\\].*"));

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match");

            void CheckOutput(SyntaxTree outputTree, int numBits, (string, string)[] fields)
            {
                var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                    .First(node => node.Identifier.ValueText == "Snapshot");
                var maskBits = outputTree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>()
                    .First(t => t.Declaration.Variables[0].Identifier.ValueText == "ChangeMaskBits");

                Assert.IsNotNull(maskBits.Declaration.Variables[0].Initializer);
                Assert.AreEqual(numBits.ToString(), maskBits.Declaration.Variables[0].Initializer!.Value.ToString());
                var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
                Assert.AreEqual(fields.Length, members.Length);
                for (int i = 0; i < fields.Length; ++i)
                {
                    Assert.AreEqual(fields[i].Item1,
                        (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text,
                        $"{i}");
                    Assert.AreEqual(fields[i].Item2, members[i].Declaration.Variables[0].Identifier.Text);
                }
            }

            var expected = new[]
            {
                ("float", "a_f_x"),
                ("float", "a_f_y"),
                ("int", "a_g"),
                ("float", "a_tf_x"),
                ("float", "a_tf_y"),
                ("float", "a_ctf_x"),
                ("float", "a_ctf_y"),
                ("float", "b_x"),
                ("float", "b_y"),
            };
            CheckOutput(results.GeneratedSources[0].SyntaxTree, 2, expected);
            CheckOutput(results.GeneratedSources[1].SyntaxTree, 7, expected);
        }

        [Test]
        public void SourceGenerator_FlatType()
        {
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(TestDataSource.FlatTypeTest);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);

            var results = GeneratorTestHelpers.RunGenerators(tree);
            var errors = results.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.AreEqual(2, results.GeneratedSources.Length, "Num generated files does not match");
            Assert.AreEqual(0, errors.Length);
            var maskBits = results.GeneratedSources[0].SyntaxTree.GetRoot().DescendantNodes()
                .OfType<FieldDeclarationSyntax>()
                .First(t => t.Declaration.Variables[0].Identifier.ValueText == "ChangeMaskBits");
            Assert.IsNotNull(maskBits.Declaration.Variables[0].Initializer);
            Assert.AreEqual("44", maskBits.Declaration.Variables[0].Initializer!.Value.ToString());
        }

        [Test]
        public void SourceGenerator_Recurse()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            using Unity.Transforms;
            namespace Unity.Netcode
            {
                public struct TestRecurse : IComponentData
                {
                    public int x;
                    public int this[int index]
                    {
                        get { return this.x; }
                        set { x = value; }
                    }
                    public TestRecurse DontSerialize { get { return new TestRecurse();} set {}}
                }

                public struct ProblematicType : IComponentData
                {
                    [GhostField] public TestRecurse MyType;
                }
            }";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(2, walker.Receiver.Candidates.Count);

            var resuls = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0, resuls.Diagnostics.Count(m => m.Severity == DiagnosticSeverity.Error));
            Assert.AreEqual(2, resuls.GeneratedSources.Length, "Num generated files does not match");
        }

        [Test]
        public void SourceGenerator_TransformsVariants()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            using Unity.Transforms;
            namespace Unity.Netcode
            {
                [GhostComponentVariation(typeof(Transforms.LocalTransform))]
                [GhostComponent(PrefabType=GhostPrefabType.All, SendTypeOptimization=GhostSendType.All)]
                public struct TranslationVariant
                {
                    [GhostField(Quantization=1000, Smoothing=SmoothingAction.InterpolateAndExtrapolate)]
                    public float3 Position;

                    [GhostField(Quantization=1000, Smoothing=SmoothingAction.InterpolateAndExtrapolate)]
                    public float Scale;

                    [GhostField(Quantization=1000, Smoothing=SmoothingAction.InterpolateAndExtrapolate)]
                    public quaternion Rotation;
                }
            }";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            //All the variants are detected as candidates
            Assert.AreEqual(1, walker.Receiver.Variants.Count);

            var resuls = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(2, resuls.GeneratedSources.Length, "Num generated files does not match");

            var outputTree = resuls.GeneratedSources[0].SyntaxTree;
            var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var expected = new[]
            {
                ("int", "Position_x"),
                ("int", "Position_y"),
                ("int", "Position_z"),
                ("int", "Scale"),
                ("int", "Rotation_x"),
                ("int", "Rotation_y"),
                ("int", "Rotation_z"),
                ("int", "Rotation_w"),
            };
            var maskBits = outputTree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>()
                .First(t => t.Declaration.Variables[0].Identifier.ValueText == "ChangeMaskBits");
            Assert.IsNotNull(maskBits.Declaration.Variables[0].Initializer);
            Assert.AreEqual("3", maskBits.Declaration.Variables[0].Initializer!.Value.ToString());
            var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual(expected.Length, members.Length);
            for (int i = 0; i < expected.Length; ++i)
            {
                Assert.AreEqual(expected[i].Item1, (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text,
                    $"{i}");
                Assert.AreEqual(expected[i].Item2, members[i].Declaration.Variables[0].Identifier.Text);
            }
        }

        [Test]
        public void SourceGenerator_VariantUseCorrectClassTypeAndHash()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            using Unity.Transforms;
            namespace Unity.Netcode
            {
                [GhostComponentVariationAttribute(typeof(Transforms.LocalTransform))]
                [GhostComponent(PrefabType=GhostPrefabType.All, SendTypeOptimization=GhostSendType.All)]
                public struct VariantTest
                {
                    [GhostField(Smoothing=SmoothingAction.Interpolate)] public float3 Position;
                }
            }";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            //All the variants are detected as candidates
            Assert.AreEqual(1, walker.Receiver.Variants.Count);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(2, results.GeneratedSources.Length, "Num generated files does not match");
            var diagnostics = results.Diagnostics;
            //Expect to see no error
            Assert.AreEqual(0, diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));
            //Parse the output and check for the class name match what we expect
            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var initBlockWalker = new InializationBlockWalker();
            outputTree.GetCompilationUnitRoot().Accept(initBlockWalker);
            Assert.IsNotNull(initBlockWalker.Intializer);
            var componentTypeAssignment = initBlockWalker.Intializer!.Expressions
                .First(e => ((AssignmentExpressionSyntax)e).Left.ToString() == "ComponentType");
            Assert.IsTrue(componentTypeAssignment.ToString().Contains("Unity.Transforms.LocalTransform"),
                componentTypeAssignment.ToString());
            var variantHashField = initBlockWalker.Intializer.Expressions
                .First(e => ((AssignmentExpressionSyntax)e).Left.ToString() == "VariantHash");
            Assert.IsTrue(variantHashField.IsKind(SyntaxKind.SimpleAssignmentExpression));
            Assert.AreNotEqual("0", ((AssignmentExpressionSyntax)variantHashField).Right.ToString());
        }

        [Test]
        public void SourceGenerator_VariantAndTargetComponentCanBeInternal()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            internal struct InternalComponent : IComponentData
            {
                public float3 Value;
            }

            [GhostComponentVariation(typeof(InternalComponent))]
            [GhostComponent(PrefabType=GhostPrefabType.All, SendTypeOptimization=GhostSendType.All)]
            internal struct InternalVariant
            {
                [GhostField(Quantization=1000, Smoothing=SmoothingAction.Interpolate)] public float3 Value;
            }

            [GhostComponentVariation(typeof(InternalComponent))]
            [GhostComponent(PrefabType=GhostPrefabType.All, SendTypeOptimization=GhostSendType.All)]
            public struct InternalVariantPublic
            {
                [GhostField(Quantization=1000, Smoothing=SmoothingAction.Interpolate)] public float3 Value;
            }
            ";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            //The internal variant is detected as candidate
            Assert.AreEqual(2, walker.Receiver.Variants.Count);

            var results = GeneratorTestHelpers.RunGenerators(tree);
            //Both the variant and the component it targets are internal. Both are supported, so no error is expected
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error),
                string.Join("\n", results.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match");

            //Parse the output and check that the registered component type is the internal adaptee
            //and that the variant hash is set (variant correctly recognized as such)
            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var initBlockWalker = new InializationBlockWalker();
            outputTree.GetCompilationUnitRoot().Accept(initBlockWalker);
            Assert.IsNotNull(initBlockWalker.Intializer);
            var componentTypeAssignment = initBlockWalker.Intializer!.Expressions
                .First(e => ((AssignmentExpressionSyntax)e).Left.ToString() == "ComponentType");
            Assert.IsTrue(componentTypeAssignment.ToString().Contains("InternalComponent"), componentTypeAssignment.ToString());
            var variantHashField = initBlockWalker.Intializer.Expressions
                .First(e => ((AssignmentExpressionSyntax)e).Left.ToString() == "VariantHash");
            Assert.AreNotEqual("0", ((AssignmentExpressionSyntax)variantHashField).Right.ToString());
        }

        [Test]
        public void SourceGenerator_Command_GenerateBufferSerializer()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            namespace Unity.Netcode { public struct NetworkTick { } }

            [GhostComponent(PrefabType=GhostPrefabType.All, SendTypeOptimization=GhostSendType.Predicted)]
            public struct CommandTest : ICommandData
            {
                [GhostField]public Unity.Netcode.NetworkTick Tick {get;set;}
                [GhostField]public int Value;
            }
            ";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match");
            var diagnostics = results.Diagnostics;
            //Expect to see one error
            if (diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error) != 0)
            {
                foreach (var d in diagnostics)
                {
                    if (d.Severity == DiagnosticSeverity.Error)
                        Console.WriteLine(d.GetMessage());
                }

                Assert.True(false, "Error found");
            }

            //Parse the output and check for the class name match what we expect
            // Ironically, the real ICommandData has `[DontSerializeForCommand] NetworkTick Tick`.
            var expected = new[] { ("int", "Value"), ("uint", "Tick") };

            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes()
                .OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual(expected.Length, members.Length);
            for (int i = 0; i < expected.Length; ++i)
            {
                Assert.AreEqual(expected[i].Item1, (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text,
                    $"{i}");
                Assert.AreEqual(expected[i].Item2, members[i].Declaration.Variables[0].Identifier.Text);
            }
        }

        [Test]
        public void SourceGenerator_ErrorIsReportedIfPropertiesAresInvalid()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            using Unity.Transforms;

            namespace Unity.Netcode { public struct NetworkTick { } }

            public struct Buffer : IBufferElementData
            {
                [GhostField] public int BValue1;                                 // Fine.
                public int BValue2;                                              // ! All fields must be GhostFields.
                [GhostField] public int BValue3;                                 // Fine.
                public int BValue4 { get; private set; }                         // ! All properties must be GhostFields.
                [GhostField] public int BValue6 { get; private set; }            // ! GhostFields must have public setters.
                [GhostField(SendData = false)] public int BValue7 { get; set; }  // Fine (SendData = false is allowed).
                [GhostField(SendData = false)] public int BValue8;               // Fine (SendData = false is allowed).
            }
            public struct CommandData : ICommandData
            {
                public Unity.Netcode.NetworkTick Tick {get;set;}                         // Fine.
                public int CValue1;                                                      // ! All fields must be GhostFields.
                [GhostField] public int CValue2;                                         // Fine.
                public ulong CValue3 { get; private set; }                               // Fine (properties with implicit backing fields can be non-GhostFields).
                [GhostField] public int CValue4 { get; }                                 // ! GhostFields must have setters.
                [GhostField(SendData = false)] public int CValue5 { get; private set; }  // Fine (SendData = false is allowed).
                [GhostField(SendData = false)] public int CValue6 { private get; set; }  // Fine (SendData = false is allowed).
            }
            public struct ComponentData : IComponentData
            {
                public int VValue1;                                    // Fine.
                [GhostField] public int VValue2;                       // Fine.
                public float VValue3 { get; private set; }             // Fine.
                public Unity.Netcode.NetworkTick VValue4 {set;}        // ! GhostFields must have getters.
                [GhostField] public int this[int i] { get {} set {} }  // ! GhostFields must not be indexers.
            }
            ";

            LogAssert.IgnoreFailingLogs = true;

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(3, walker.Receiver.Candidates.Count);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            //only the command serializer
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match");
            //But some errors are reported too
            var diagnostics = results.Diagnostics.Where(m => m.Severity == DiagnosticSeverity.Error).ToArray();
            int i = 0;
            Assert.True(diagnostics[i++].GetMessage()
                .StartsWith("It is not possible to serialize property Buffer.BValue6 because the setter is not public.",
                    StringComparison.Ordinal));
            Assert.True(diagnostics[i++].GetMessage()
                .StartsWith("GhostField missing on field Buffer.BValue2.", StringComparison.Ordinal));
            Assert.True(diagnostics[i++].GetMessage()
                .StartsWith("It is not possible to serialize property CommandData.CValue4 because does not have setter. Both setter and getters are required.",
                    StringComparison.Ordinal));
            Assert.True(diagnostics[i++].GetMessage().StartsWith("GhostField missing on field CommandData.CValue1.",
                StringComparison.Ordinal));
            Assert.True(diagnostics[i++].GetMessage()
                .StartsWith("GhostField missing on field CommandData.Tick.", StringComparison.Ordinal));
            Assert.True(diagnostics[i++].GetMessage()
                .StartsWith("It is not possible to serialize property ComponentData.this[int] because it is an indexer like property.",
                    StringComparison.Ordinal));
            Assert.True(diagnostics[i++].GetMessage()
                .StartsWith("It is not possible to serialize property CommandData.CValue4 because does not have setter. Both setter and getters are required.",
                    StringComparison.Ordinal));
            Assert.AreEqual(7, diagnostics.Length);
        }

        [Test]
        public void SourceGenerator_ErrorIsReported_IfStructInheritFromMultipleInterfaces()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            using Unity.Transforms;

            namespace Unity.Netcode { public struct NetworkTick { } }

            namespace Test
            {
                public struct Invalid1 : IComponentData, IRpcCommand
                {
                    public int Value1;
                }
                public struct Invalid2 : IComponentData, ICommandData
                {
                    public Unity.Netcode.NetworkTick Tick {get;set}
                    public int Value1;
                }
                public struct Invalid3 : IComponentData, IBufferElementData
                {
                    public int Value1;
                }
                public struct Invalid4: IBufferElementData, ICommandData
                {
                    public Unity.Netcode.NetworkTick Tick {get;set}
                    public int Value1;
                }
                public struct Invalid5 : IBufferElementData, IRpcCommand
                {
                    public int Value1;
                }
            }
            ";

            LogAssert.Expect(LogType.Error, new Regex(@"struct Test\.Invalid1 cannot implement Component\,Rpc interfaces at the same time"));
            LogAssert.Expect(LogType.Error, new Regex(@"struct Test\.Invalid2 cannot implement Component\,CommandData interfaces at the same time"));
            LogAssert.Expect(LogType.Error, new Regex(@"struct Test\.Invalid3 cannot implement Component\,Buffer interfaces at the same time"));
            LogAssert.Expect(LogType.Error, new Regex(@"struct Test\.Invalid4 cannot implement Buffer\,CommandData interfaces at the same time"));
            LogAssert.Expect(LogType.Error, new Regex(@"struct Test\.Invalid5 cannot implement Buffer\,Rpc interfaces at the same time"));

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(5, walker.Receiver.Candidates.Count);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0, results.GeneratedSources.Length, "Num generated files does not match");
            var diagnostics = results.Diagnostics.Where(m => m.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.AreEqual(5, diagnostics.Length);
            Assert.True(diagnostics[0].GetMessage()
                .StartsWith("struct Test.Invalid1 cannot implement Component,Rpc interfaces at the same time",
                    StringComparison.Ordinal));
            Assert.True(diagnostics[1].GetMessage()
                .StartsWith("struct Test.Invalid2 cannot implement Component,CommandData interfaces at the same time",
                    StringComparison.Ordinal));
            Assert.True(diagnostics[2].GetMessage()
                .StartsWith("struct Test.Invalid3 cannot implement Component,Buffer interfaces at the same time",
                    StringComparison.Ordinal));
            Assert.True(diagnostics[3].GetMessage()
                .StartsWith("struct Test.Invalid4 cannot implement Buffer,CommandData interfaces at the same time",
                    StringComparison.Ordinal));
            Assert.True(diagnostics[4].GetMessage()
                .StartsWith("struct Test.Invalid5 cannot implement Buffer,Rpc interfaces at the same time",
                    StringComparison.Ordinal));
        }

        [Test]
        public void SourceGenerator_SubTypes()
        {
            var customTemplates = @"
            using Unity.Netcode;
            using System.Collections.Generic;
            namespace Unity.Netcode.Generators
            {
                internal static partial class UserDefinedTemplates
                {
                    static partial void RegisterTemplates(List<TypeRegistryEntry> templates)
                    {
                        templates.AddRange(new[]
                        {
                            new TypeRegistryEntry
                            {
                                Type = ""System.Single"",
                                Quantized = true,
                                Smoothing = SmoothingAction.InterpolateAndExtrapolate,
                                SupportCommand = false,
                                Composite = false,
                                SubType = 1,
                                Template = ""/Path/To/MyTemplate"", // can't use existing NetCode.GhostSnapshotValueFloatUnquantized.cs, needs to be user template
                            },
                        });
                    }
                }
            }";
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            public struct MyType : IComponentData
            {
                [GhostField(SubType=1, Smoothing = SmoothingAction.InterpolateAndExtrapolate, Quantization=1000)] public float AngleType;
            }
            ";

            var additionalTexts = ImmutableArray.Create(new AdditionalText[]
            {
                new GeneratorTestHelpers.InMemoryAdditionalFile(
                    $"/Path/To/MyTemplate{NetCodeSourceGenerator.NETCODE_ADDITIONAL_FILE}",
                    $"#templateid:/Path/To/MyTemplate\n{TestDataSource.CustomTemplate}")
            });

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);

            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);
            //Check generated files match
            var templateTree = CSharpSyntaxTree.ParseText(customTemplates);

            var compilation = GeneratorTestHelpers.CreateCompilation(tree, templateTree);
            var driver = GeneratorTestHelpers.CreateGeneratorDriver().AddAdditionalTexts(additionalTexts);
            var results = driver.RunGenerators(compilation).GetRunResult().Results[0];

            Assert.AreEqual(2, results.GeneratedSources.Length, "Num generated files does not match");

            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var expected = new[]
            {
                ("int", "AngleType_x"),
                ("int", "AngleType_y"),
            };
            var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual(expected.Length, members.Length);
            for (int i = 0; i < expected.Length; ++i)
            {
                Assert.AreEqual(expected[i].Item1, (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text,
                    $"{i}");
                Assert.AreEqual(expected[i].Item2, members[i].Declaration.Variables[0].Identifier.Text);
            }
        }

        [Test]
        public void SourceGenerator_GhostComponentWithNoFields()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            [GhostComponent]
            public struct MyData : IComponentData
            {
                public float MyField;
            }
            [GhostComponent]
            public struct MyCommand : ICommandData
            {
                public float MyField;
            }
            [GhostComponent]
            public struct MyBuffer : IBufferElementData
            {
                public float MyField;
            }
            ";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            var results = GeneratorTestHelpers.RunGenerators(tree);

            // No error during processing
            Assert.AreEqual(0, results.Diagnostics.Count(m => m.Severity == DiagnosticSeverity.Error));
            // No ghost snapshot serializer is generated (but does contain serializer collection with empty variants + client-to-server command serializer)
            Assert.AreEqual(2, results.GeneratedSources.Length, "Num generated files does not match");
            Assert.IsTrue(results.GeneratedSources[0].SourceText.ToString().Contains("SerializerIndex = -1"));
            Assert.AreEqual(false,
                results.GeneratedSources[1].SyntaxTree.ToString().Contains("GhostComponentSerializer.State"));
        }

        [Test]
        public void SourceGenerator_GhostComponentWithInvalidField()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            [GhostComponent]
            public struct MyType : IComponentData
            {
                [GhostField] public char MyField;
            }
            ";
            LogAssert.Expect(LogType.Error, new Regex("Inside type 'Unity_Netcode_Test_Generated_MyType', we could not find the exact template for field 'MyField' with"));
            for (int i = 0; i < s_BaseKnownTypeCount; i++)
            {
                LogAssert.Expect(LogType.Error, new Regex(".*known template type:.*"));
            }

            for (int i = 0; i < s_BaseKnownSubtypesCount; i++)
            {
                LogAssert.Expect(LogType.Error, new Regex(".*known subtype.*"));
            }

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            // foreach (var msg in results.Diagnostics)
            //     Console.WriteLine($"ERROR: {msg.GetMessage()}");
            var errors = results.Diagnostics.Where(m => m.Severity == DiagnosticSeverity.Error).ToArray();
            // 1 actual error + the known template and subtype listing lines
            Assert.AreEqual(1 + s_BaseKnownTypeCount + s_BaseKnownSubtypesCount, errors.Length);
            Assert.IsTrue(errors[0].GetMessage()
                .Contains(
                    "Inside type 'Unity_Netcode_Test_Generated_MyType', we could not find the exact template for field 'MyField' with configuration 'Type:System.Char Key:System.Char (quantized=-1 composite=False smoothing=0 subtype=0)'"));
        }

        [Test]
        public void SourceGenerator_QuantizeError()
        {
            var customTemplates = @"
            using Unity.Netcode;
            using System.Collections.Generic;
            namespace Unity.Netcode.Generators
            {
                internal static partial class UserDefinedTemplates
                {
                    static partial void RegisterTemplates(List<TypeRegistryEntry> templates)
                    {
                        templates.AddRange(new[]
                        {
                            new TypeRegistryEntry
                            {
                                Type = ""System.Single"",
                                Quantized = true,
                                Smoothing = SmoothingAction.Clamp
                                SupportCommand = false,
                                Composite = false,
                                SubType = 1,
                                Template = $""NetCode.GhostSnapshotValueFloat.cs""
                            },
                        });
                    }
                }
            }";
            var testDataWrong = @"
            using Unity.Entities;
            using Unity.Netcode;

            public struct MyType : IComponentData
            {
                [GhostField(SubType=1)] public float AngleType;
            }
            ";
            var testDataCorrect = @"
            using Unity.Entities;
            using Unity.Netcode;

            public struct MyType : IComponentData
            {
                [GhostField(SubType=1, Quantization=1)] public float AngleType;
            }
            ";


            var validErrorString = "we could not find the exact template for field 'AngleType' with configuration 'Type:System.Single Key:System.Single (quantized=-1 composite=False smoothing=0 subtype=1)'";
            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape(validErrorString)));

            var knownTypeCount = s_BaseKnownTypeCount + 1; // +1 for the user template
            var knownSubTypeCount = s_BaseKnownSubtypesCount + 1; // +1 for the user subtype

            for (int i = 0; i < knownTypeCount; i++)
            {
                LogAssert.Expect(LogType.Error, new Regex(".*known template type:.*"));
            }

            for (int i = 0; i < knownSubTypeCount; i++)
            {
                LogAssert.Expect(LogType.Error, new Regex(".*known subtype:.*"));
            }

            var tree = CSharpSyntaxTree.ParseText(testDataWrong);
            var templateTree = CSharpSyntaxTree.ParseText(customTemplates);
            var results = GeneratorTestHelpers.RunGenerators(tree, templateTree);
            var diagnostics = results.Diagnostics.Where(m => m.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.AreEqual(1 + knownTypeCount + knownSubTypeCount, diagnostics.Length); // 1 actual error + the listing lines
            Assert.IsTrue(diagnostics[0].GetMessage().Contains(validErrorString));

            tree = CSharpSyntaxTree.ParseText(testDataCorrect);
            templateTree = CSharpSyntaxTree.ParseText(customTemplates);
            results = GeneratorTestHelpers.RunGenerators(tree, templateTree);
            Assert.AreEqual(2, results.GeneratedSources.Length, "Num generated files does not match");
            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var expected = new[]
            {
                ("int", "AngleType"),
            };
            var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual(expected.Length, members.Length);
            for (int i = 0; i < expected.Length; ++i)
            {
                Assert.AreEqual(expected[i].Item1, (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text,
                    $"{i}");
                Assert.AreEqual(expected[i].Item2, members[i].Declaration.Variables[0].Identifier.Text);
            }
        }

        [Test]
        public void SourceGenerator_SubTypeCompositeError()
        {
            var customTemplates = @"
            using Unity.Netcode;
            using System.Collections.Generic;
            namespace Unity.Netcode.Generators
            {
                internal static partial class UserDefinedTemplates
                {
                    static partial void RegisterTemplates(List<TypeRegistryEntry> templates)
                    {
                        templates.AddRange(new[]
                        {
                            new TypeRegistryEntry
                            {
                                Type = ""Unity.Mathematics.float3"",
                                SubType = 1,
                                Quantized = true,
                                Smoothing = SmoothingAction.InterpolateAndExtrapolate,
                                SupportCommand = false,
                                Composite = true,
                                Template = ""/Path/To/MyTemplate"",
                            }
                        });
                    }
                }
            }";
            var testData = @"
            using Unity.Mathematics;
            using Unity.Netcode;
            using Unity.Transforms;

            [GhostComponentVariation(typeof(LocalTransform), ""Translation - 2D"")]
            [GhostComponent(PrefabType = GhostPrefabType.All, SendTypeOptimization = GhostSendType.All)]
            public struct Translation2d
            {
                [GhostField(Quantization=1000, Composite=true, Smoothing=SmoothingAction.InterpolateAndExtrapolate, SubType=1)]
                public float3 Position;
            }
            ";
            //this is an hacky way to make this supported by both 2020.x and 2021+
            //we se the templateId the same as the path, so this is resolved correclty in both case.
            var additionalTexts = ImmutableArray.Create(new AdditionalText[]
            {
                new GeneratorTestHelpers.InMemoryAdditionalFile(
                    $"/Path/To/MyTemplate{NetCodeSourceGenerator.NETCODE_ADDITIONAL_FILE}",
                    $"#templateid:/Path/To/MyTemplate\n{TestDataSource.CustomTemplate}")
            });
            LogAssert.Expect(LogType.Error, new Regex("'.*Translation2d' defines a field 'Position' with GhostField configuration 'Type\\:Unity\\.Mathematics\\.float3 Key:Unity\\.Mathematics\\.float3 \\(quantized=1000 composite=True smoothing=3 subtype=1\\)'\\ using an invalid configuration: Subtyped types cannot also be defined as composite"));
            LogAssert.Expect(LogType.Error, new Regex("Inside type '.*Translation2d', we could not find the exact template for field 'Position' with configuration 'Type\\:Unity\\.Mathematics\\.float3 Key:Unity\\.Mathematics\\.float3 \\(quantized=1000 composite=True smoothing=3 subtype=1\\)'\\, which means that netcode cannot serialize this type"));

            var knownTemplatesCountWithUserTemplates = s_BaseKnownTypeCount + 1;
            for (int i = 0; i < knownTemplatesCountWithUserTemplates; i++)
            {
                LogAssert.Expect(LogType.Error, new Regex(".*known template type:.*"));
            }

            for (int i = 0; i < s_BaseKnownSubtypesCount + 1; i++)
            {
                LogAssert.Expect(LogType.Error, new Regex(".*known subtype:.*"));
            }

            var tree = CSharpSyntaxTree.ParseText(testData);
            {
                var templateTree = CSharpSyntaxTree.ParseText(customTemplates);
                var compilation = GeneratorTestHelpers.CreateCompilation(tree, templateTree);
                var driver = GeneratorTestHelpers.CreateGeneratorDriver().AddAdditionalTexts(additionalTexts);
                var results = driver.RunGenerators(compilation).GetRunResult();
                var diagnostics = results.Diagnostics.Where(m => m.Severity == DiagnosticSeverity.Error).ToArray();
                Assert.That(diagnostics[0].GetMessage().Contains("Subtyped types cannot also be defined as composite"));
            }

            customTemplates =
                customTemplates.Replace("Composite = true", "Composite = false", StringComparison.Ordinal);
            {
                // Fix issue and verify it now works as expected (composite true->false)
                var templateTree = CSharpSyntaxTree.ParseText(customTemplates);
                var compilation = GeneratorTestHelpers.CreateCompilation(tree, templateTree);
                var driver = GeneratorTestHelpers.CreateGeneratorDriver().AddAdditionalTexts(additionalTexts);
                var results = driver.RunGenerators(compilation).GetRunResult();
                Assert.AreEqual(2, results.GeneratedTrees.Length, "Num generated files does not match");
                var outputTree = results.GeneratedTrees[0];
                var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                    .First(node => node.Identifier.ValueText == "Snapshot");
                var expected = new[]
                {
                    ("int", "Position_x"),
                    ("int", "Position_y"),
                };
                var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
                Assert.AreEqual(expected.Length, members.Length);
                for (int i = 0; i < expected.Length; ++i)
                {
                    Assert.AreEqual(expected[i].Item1,
                        (members[i].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text, $"{i}");
                    Assert.AreEqual(expected[i].Item2, members[i].Declaration.Variables[0].Identifier.Text);
                }
            }
        }

        [Test]
        public void SourceGenerator_GhostComponentAttributeDefaultsAreCorrect()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            public struct DefaultComponent : IComponentData
            {
                [GhostField] public int Value;
            }";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);

            //Parse the output and check that the flag on the generated class is correct (one source is registration system)
            Assert.AreEqual(2, results.GeneratedSources.Count(), "Num generated files does not match");
            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var initBlockWalker = new InializationBlockWalker();
            outputTree.GetCompilationUnitRoot().Accept(initBlockWalker);
            Assert.IsNotNull(initBlockWalker.Intializer);

            // SendTypeOptimization=GhostSendType.All and PrefabType=GhostPrefabType.All makes the SendMask interpolated+predicted
            var componentTypeAssignment = initBlockWalker.Intializer!.Expressions.First(e =>
                ((AssignmentExpressionSyntax)e).Left.ToString() == "SendMask") as AssignmentExpressionSyntax;
            Assert.That(componentTypeAssignment, Is.Not.Null);
            Assert.AreEqual(componentTypeAssignment!.Right.ToString(),
                "GhostSendType.AllClients");

            // OwnerSendType = SendToOwnerType.All
            componentTypeAssignment = initBlockWalker.Intializer.Expressions.FirstOrDefault(e =>
                ((AssignmentExpressionSyntax)e).Left.ToString() == "SendToOwner") as AssignmentExpressionSyntax;
            Assert.That(componentTypeAssignment, Is.Not.Null);
            Assert.AreEqual(componentTypeAssignment!.Right.ToString(), "SendToOwnerType.All");

            // TODO: Fix this, as it has been moved to the SS.
            // SendDataForChildEntity = false
            // componentTypeAssignmet = initBlockWalker.intializer.Expressions.FirstOrDefault(e =>
            //         ((AssignmentExpressionSyntax) e).Left.ToString() == "SendForChildEntities") as
            //     AssignmentExpressionSyntax;
            // Assert.IsNotNull(componentTypeAssignmet);
            // Assert.AreEqual(componentTypeAssignmet.Right.ToString(), "0");
        }

        [Test]
        public void SourceGenerator_SendToChildEntityIsSetCorrectly()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            using Unity.Transforms;
            namespace Unity.Netcode
            {
                public struct SendToChildDefault : IComponentData
                {
                    [GhostField] public int Value;
                }
                [GhostComponent(SendDataForChildEntity=true)]
                public struct SendToChild : IComponentData
                {
                    [GhostField] public int Value;
                }
                [GhostComponent(SendDataForChildEntity=false)]
                public struct DontSendToChild : IComponentData
                {
                    [GhostField] public int Value;
                }
            }";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);

            Assert.AreEqual(4, results.GeneratedSources.Length, "Num generated files does not match");
            var diagnostics = results.Diagnostics;
            Assert.AreEqual(0, diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));
            //Parse the output and check that the flag on the generated class is correct
            for (int i = 0; i < 3; ++i)
            {
                var outputTree = results.GeneratedSources[i].SyntaxTree;
                var initBlockWalker = new InializationBlockWalker();
                outputTree.GetCompilationUnitRoot().Accept(initBlockWalker);
                Assert.IsNotNull(initBlockWalker.Intializer);

                // TODO: Fix this, as it has been moved to the SS.
                // var componentTypeAssignmet = initBlockWalker.intializer.Expressions.FirstOrDefault(e =>
                //         ((AssignmentExpressionSyntax) e).Left.ToString() == "SendForChildEntities") as
                //     AssignmentExpressionSyntax;
                // Assert.IsNotNull(componentTypeAssignmet);
                // Assert.AreEqual(componentTypeAssignmet.Right.ToString(), (i == 1 ? "1" : "0"), "Only the GhostComponent explicitly sending child entities should have that flag.");
            }
        }

        [Test]
        [TestCase(GhostPrefabType.All, GhostSendType.AllClients,
            ExpectedResult = "GhostSendType.AllClients")]
        [TestCase(GhostPrefabType.All, GhostSendType.OnlyPredictedClients,
            ExpectedResult = "GhostSendType.OnlyPredictedClients")]
        [TestCase(GhostPrefabType.All, GhostSendType.OnlyInterpolatedClients,
            ExpectedResult = "GhostSendType.OnlyInterpolatedClients")]
        [TestCase(GhostPrefabType.PredictedClient, GhostSendType.OnlyPredictedClients,
            ExpectedResult = "GhostSendType.OnlyPredictedClients")]
        [TestCase(GhostPrefabType.PredictedClient, GhostSendType.OnlyInterpolatedClients,
            ExpectedResult = "GhostSendType.OnlyPredictedClients")]
        [TestCase(GhostPrefabType.InterpolatedClient, GhostSendType.OnlyPredictedClients,
            ExpectedResult = "GhostSendType.OnlyInterpolatedClients")]
        [TestCase(GhostPrefabType.InterpolatedClient, GhostSendType.OnlyInterpolatedClients,
            ExpectedResult = "GhostSendType.OnlyInterpolatedClients")]
        [TestCase(GhostPrefabType.Server, GhostSendType.AllClients,
            ExpectedResult = "GhostSendType.DontSend")]
        public string SourceGenerator_SendType_IsSetCorrectly(GhostPrefabType prefabType, GhostSendType sendType)
        {
            var testData = $@"
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            using Unity.Transforms;

            [GhostComponent(PrefabType=GhostPrefabType.{prefabType}, SendTypeOptimization=GhostSendType.{sendType})]
            public struct SendToChild : IComponentData
            {{
                [GhostField] public int Value;
            }}
            }}";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);

            Assert.AreEqual(2, results.GeneratedSources.Length, "Num generated files does not match");
            var diagnostics = results.Diagnostics;
            Assert.AreEqual(0, diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));
            //Parse the output and check that the flag on the generated class is correct
            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var initBlockWalker = new InializationBlockWalker();
            outputTree.GetCompilationUnitRoot().Accept(initBlockWalker);
            Assert.IsNotNull(initBlockWalker.Intializer);
            var componentTypeAssignment = initBlockWalker.Intializer!.Expressions.FirstOrDefault(e =>
                ((AssignmentExpressionSyntax)e).Left.ToString() == "SendMask") as AssignmentExpressionSyntax;
            Assert.IsNotNull(componentTypeAssignment);
            return componentTypeAssignment!.Right.ToString();
        }

        [Test]
        public void SourceGenerator_Validate_OnlyReport_KeywordNotSubst()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            namespace Unity.Netcode { public struct NetworkTick { } }

            namespace __GHOST_NAMESPACE__
            {
                public enum InvalidEnum
                {
                    Value = 0
                }
                public struct CantBeValid : IComponentData
                {
                    [GhostField]
                    public int field;
                }
            }
            namespace __UNDERSCORE_IS_WELCOME__
            {
                public struct __DUNNO_WHAT_BUT_IT_IS_VALID__ : IComponentData
                {
                    [GhostField]
                    public int __GHOST_IS_RESERVED;
                    [GhostField]
                    public int __ValidField;
                }

                public struct __My_Command__: ICommandData
                {
                    public Unity.Netcode.NetworkTick Tick {get;set;}
                    public int __ValidField;
                    public int __COMMAND_IS_RESERVED;
                }
            }";
            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape("Invalid namespace __GHOST_NAMESPACE__ for CantBeValid. __GHOST and __COMMAND are reserved prefixes and cannot be used in namspace, type and field names")));
            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape("Invalid field name '__UNDERSCORE_IS_WELCOME__.__DUNNO_WHAT_BUT_IT_IS_VALID__.__GHOST_IS_RESERVED'. __GHOST and __COMMAND are reserved prefixes and cannot be used in namespace, type and field names!")));
            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape("Invalid field name '__UNDERSCORE_IS_WELCOME__.__My_Command__.__COMMAND_IS_RESERVED'. __GHOST and __COMMAND are reserved prefixes and cannot be used in namespace, type and field names")));

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            var errorCount = 0;
            for (int i = 0; i < results.Diagnostics.Length; ++i)
            {
                if (results.Diagnostics[i].Severity == DiagnosticSeverity.Error)
                {
                    Console.WriteLine(results.Diagnostics[i].ToString());
                    ++errorCount;
                }
            }


            Assert.AreEqual(3, errorCount, "errorCount");
        }

        [Test]
        public void SourceGenerator_DisambiguateEntity()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            namespace Unity.Entities
            {
                public struct Entity<T>
                {
                    public Entity ent;
                }
            }
            namespace B
            {
                public struct TestComponent : IComponentData
                {
                    [GhostField] public Entity<int> genericEntity;
                }

                public struct TestComponent2 : IComponentData
                {
                    [GhostField] public Entity entity;
                }
            }
            ";
            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0,
                results.Diagnostics.Count(d =>
                    d.Severity == DiagnosticSeverity.Error || d.Severity == DiagnosticSeverity.Error));
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match");
            Assert.IsTrue(results.GeneratedSources[0].SourceText.ToString().Contains("TestComponent"));
            Assert.IsTrue(results.GeneratedSources[1].SourceText.ToString().Contains("TestComponent2"));

            var outputTree = results.GeneratedSources[0].SyntaxTree;
            var snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual("int", (members[0].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            Assert.AreEqual("genericEntity_ent", members[0].Declaration.Variables[0].Identifier.Text);
            Assert.AreEqual("uint", (members[1].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            Assert.AreEqual("genericEntity_entSpawnTick", members[1].Declaration.Variables[0].Identifier.Text);

            outputTree = results.GeneratedSources[1].SyntaxTree;
            snapshotDataSyntax = outputTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            members = snapshotDataSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual("int", (members[0].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            Assert.AreEqual("entity", members[0].Declaration.Variables[0].Identifier.Text);
            Assert.AreEqual("uint", (members[1].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            Assert.AreEqual("entitySpawnTick", members[1].Declaration.Variables[0].Identifier.Text);
        }

        [Test]
        public void SourceGenerator_SameClassInDifferentNamespace_UseCorrectHintName()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            namespace A
            {
                public struct TestComponent : IComponentData
                {
                    [GhostField] public int value;
                }
            }
            namespace B
            {
                public struct TestComponent : IComponentData
                {
                    [GhostField] public int value;
                }
            }
            ";
            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            var errorCount = 0;
            for (int i = 0; i < results.Diagnostics.Length; ++i)
            {
                if (results.Diagnostics[i].Severity == DiagnosticSeverity.Error)
                {
                    Console.WriteLine(results.Diagnostics[i].ToString());
                    ++errorCount;
                }
            }

            Assert.AreEqual(0, errorCount);
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match");

            Assert.That(results.GeneratedSources[0].HintName, Is.Not.EqualTo(results.GeneratedSources[1].HintName));
            Assert.That(results.GeneratedSources[0].HintName, Is.Not.EqualTo(results.GeneratedSources[2].HintName));
            Assert.That(results.GeneratedSources[1].HintName, Is.Not.EqualTo(results.GeneratedSources[2].HintName));
        }

        [Test]
        public void SourceGenerator_VeryLongFileName_Works()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            namespace VERYVERYVERYLONG.VERYVERYVERYLONG.VERYVERYVERYLONG.VERYVERYVERYLONG.VERYVERYVERYLONG.VERYVERYVERYLONG.VERYVERYVERYLONG.VERYVERYVERYLONG.VERYVERYVERYLONG
            {
                public struct TestComponent : IComponentData
                {
                    [GhostField] public int value;
                }
            }
            ";
            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            var errorCount = 0;
            for (int i = 0; i < results.Diagnostics.Length; ++i)
            {
                if (results.Diagnostics[i].Severity == DiagnosticSeverity.Error)
                {
                    Console.WriteLine(results.Diagnostics[i].ToString());
                    ++errorCount;
                }
            }

            Assert.AreEqual(0, errorCount);
            Assert.AreEqual(2, results.GeneratedSources.Length, "Num generated files does not match");

            Assert.That(results.GeneratedSources[0].HintName, Is.Not.Null);
            Assert.That(results.GeneratedSources[1].HintName, Is.Not.Null);
            Assert.That(results.GeneratedSources[0].HintName, Is.Not.EqualTo(results.GeneratedSources[1].HintName));
            Assert.That(results.GeneratedSources[0].HintName.Length, Is.GreaterThan(10));
            Assert.That(results.GeneratedSources[0].HintName.Length, Is.LessThan(50));
            Assert.That(results.GeneratedSources[1].HintName.Length, Is.GreaterThan(10));
            Assert.That(results.GeneratedSources[1].HintName.Length, Is.LessThan(50));
        }

        [Test]
        public void SourceGenerator_InputComponentData()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            namespace Unity.Test
            {
                public struct PlayerInput : IInputComponentData
                {
                    public int Horizontal;
                    public int Vertical;
                    public InputEvent Jump;
                }
            }
            ";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);

            // Should get input buffer struct (InputBufferData etc) and the command data (ICommandDataSerializer etc) generated from that
            // and the registration system with the empty variant registration data
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match");
            var bufferSourceData = results.GeneratedSources[0].SyntaxTree;
            var commandSourceData = results.GeneratedSources[1].SyntaxTree;

            var inputBufferSyntax = bufferSourceData.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .FirstOrDefault(node => node.Identifier.ValueText.Contains("PlayerInputEventHelper"));
            Assert.IsNotNull(inputBufferSyntax);
            var commandSyntax = commandSourceData.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .FirstOrDefault(node => node.Identifier.ValueText.Contains("PlayerInputInputBufferDataSerializer"));
            Assert.IsNotNull(commandSyntax);

            // Verify the 3 variables are being serialized in the command serialize methods (normal one and baseline one)
            var commandSerializerSyntax = commandSourceData.GetRoot().DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(node => node.Identifier.ValueText == "Serialize");
            Assert.IsNotNull(commandSerializerSyntax);
            Assert.AreEqual(2, commandSerializerSyntax.Count());
            foreach (var serializerMethod in commandSerializerSyntax)
                Assert.AreEqual(3,
                    serializerMethod.GetText().Lines.Where((line => line.ToString().Contains("data."))).Count());
        }

        [Test]
        public void SourceGenerator_InputComponentDataComplex()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            public class ParentClass1
            {
                public class ParentClass2
                {
                    public struct PlayerInput : IInputComponentData
                    {
                        public DataComposition Data;
                    }
                }
            }

            struct DataComposition
            {
                public int Horizontal;
                public int Vertical;
                public InputEvent Jump;
            }
            ";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);

            // 1 - ParentClass1_ParentClass2_PlayerInputInputBufferData
            // 2 - ParentClass1_ParentClass2_PlayerInputInputBufferDataSerializer
            // 3 - GhostComponentSerializerRegistrationSystem
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match");
            var bufferSourceData = results.GeneratedSources[0].SyntaxTree;
            var commandSourceData = results.GeneratedSources[1].SyntaxTree;

            var inputBufferSyntax = bufferSourceData.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .FirstOrDefault(node =>
                    node.Identifier.ValueText.Contains("ParentClass1_ParentClass2_PlayerInputEventHelper"));
            Assert.IsNotNull(inputBufferSyntax);
            var commandSyntax = commandSourceData.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .FirstOrDefault(node =>
                    node.Identifier.ValueText.Contains("ParentClass1_ParentClass2_PlayerInputInputBufferDataSerializer"));
            Assert.IsNotNull(commandSyntax);

            // Verify the 3 variables are being serialized in the command serialize methods (normal one and baseline one)
            var commandSerializerSyntax = commandSourceData.GetRoot().DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(node => node.Identifier.ValueText == "Serialize");
            Assert.IsNotNull(commandSerializerSyntax);
            Assert.AreEqual(2, commandSerializerSyntax.Count());
            foreach (var serializerMethod in commandSerializerSyntax)
                Assert.AreEqual(3,
                    serializerMethod.GetText().Lines.Where((line => line.ToString().Contains("data."))).Count());
        }

        [Test]
        public void SourceGenerator_InputComponentData_RemotePlayerInputPrediction()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            namespace Unity.Netcode
            {
                public struct NetworkTick { }
                public interface IInputComponentData
                {
                     public NetworkTick Tick {get;set}
                }
            }

            namespace Unity.Test
            {
                public struct PlayerInput : IInputComponentData
                {
                    [GhostField] public int Horizontal;
                    [GhostField] public int Vertical;
                    [GhostField] public InputEvent Jump;
                }
            }
            ";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);

            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(4, results.GeneratedSources.Length, "Num generated files does not match");
            var bufferSourceData = results.GeneratedSources[0].SyntaxTree;
            var commandSourceData = results.GeneratedSources[1].SyntaxTree;
            var componentSourceData = results.GeneratedSources[2].SyntaxTree;
            var registrationSourceData = results.GeneratedSources[3].SyntaxTree;
            var inputBufferSyntax = bufferSourceData.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .FirstOrDefault(node => node.Identifier.ValueText.Contains("PlayerInputEventHelper"));
            Assert.IsNotNull(inputBufferSyntax);

            var commandSyntax = commandSourceData.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText.Contains("PlayerInputInputBufferDataSerializer"));
            var sourceText = commandSyntax.GetText();
            Assert.AreEqual(0, sourceText.Lines.Where((line => line.ToString().Contains("data.Tick"))).Count());

            var componentSyntax = componentSourceData.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .Where(node => node.Identifier.ValueText.Contains("PlayerInputInputBufferDataGhostComponentSerializer"))
                .ToArray();

            // Verify the component snapshot data is set up correctly, this means the ghost fields
            // are configured properly in the generated input buffer for remote player prediction
            var snapshotSyntax = componentSyntax[0].DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var fields = snapshotSyntax.DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual("int", (fields[0].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            Assert.AreEqual("InternalInput_Horizontal", fields[0].Declaration.Variables[0].Identifier.Text);
            Assert.AreEqual("int", (fields[1].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            Assert.AreEqual("InternalInput_Vertical", fields[1].Declaration.Variables[0].Identifier.Text);
            Assert.AreEqual("uint", (fields[2].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            Assert.AreEqual("InternalInput_Jump_Count", fields[2].Declaration.Variables[0].Identifier.Text);
            // Ironically, the real ICommandData has `[DontSerializeForCommand] NetworkTick Tick`.
            Assert.AreEqual("uint", (fields[3].Declaration.Type as PredefinedTypeSyntax)?.Keyword.Text);
            Assert.AreEqual("Tick", fields[3].Declaration.Variables[0].Identifier.Text);

            var maskBits = componentSyntax[0].DescendantNodes().OfType<FieldDeclarationSyntax>()
                .First(t => t.Declaration.Variables[0].Identifier.ValueText == "ChangeMaskBits");
            var equalsValueClauseSyntax = maskBits.Declaration.Variables[0].Initializer;
            Assert.That(equalsValueClauseSyntax, Is.Not.Null);
            Assert.AreEqual("4", equalsValueClauseSyntax!.Value.ToString());

            // Verify the ghost component parameters are set up properly for the input buffer to synch
            // in the ghost snapshots for remote players
            sourceText = componentSyntax[1].GetText();
            Assert.AreEqual(1,
                sourceText.Lines.Where((line => line.ToString().Contains("PrefabType = GhostPrefabType.All"))).Count());
            Assert.AreEqual(1,
                sourceText.Lines.Where((line => line.ToString().Contains("SendMask = GhostSendType.AllClients")))
                    .Count());
            Assert.AreEqual(1,
                sourceText.Lines
                    .Where((line => line.ToString().Contains("SendToOwner = SendToOwnerType.SendToNonOwner"))).Count());

            var registrationSyntax = registrationSourceData.GetRoot().DescendantNodes().OfType<SimpleBaseTypeSyntax>()
                .FirstOrDefault(node => node.ToString().Contains("IGhostComponentSerializerRegistration"));
            Assert.IsNotNull(registrationSyntax);
            var foundLinesCount = new Regex("data\\.AddSerializer\\(.*PlayerInputInputBufferDataGhostComponentSerializer\\.GetState.*\n").Matches(registrationSourceData.GetText().ToString()).Count;
            Assert.AreEqual(1, foundLinesCount);
        }

        [Test]
        public void SourceGenerator_InputComponentData_NestedInClass_GhostField_RegistrationMatchesSerializer()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            namespace Unity.Test
            {
                internal class OuterHost
                {
                    internal struct PlayerInput : IInputComponentData
                    {
                        [GhostField] public int Horizontal;
                    }
                }
            }
            ";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);

            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));
            Assert.AreEqual(4, results.GeneratedSources.Length, "Num generated files does not match");
            var registrationText = results.GeneratedSources[3].SyntaxTree.GetText().ToString();
            Assert.IsFalse(registrationText.Contains("+"),
                "Ghost registration must not use Roslyn '+' nested-type markers in generated identifiers.");
            var foundLinesCount = new Regex(@"data\.AddSerializer\(.*OuterHost_PlayerInputInputBufferDataGhostComponentSerializer\.GetState").Matches(registrationText).Count;
            Assert.AreEqual(1, foundLinesCount);
        }

        [Test]
        public void SourceGenerator_InputComponentData_NamespaceCollidingWithAssembly_UsesGlobalQualifiedNames()
        {
            // Test assembly name is Unity.Netcode.Test (see GeneratorTestHelpers.GeneratedAssemblyName).
            // namespace Unity.Netcode.Test.Generated nests inside Unity.Netcode.Test, so a duplicate
            // child namespace shadows unqualified user type references in generated registration code.
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            namespace Unity.Netcode.Test
            {
                public struct SomeInput : IInputComponentData
                {
                    public float asdf;
                }
            }

            namespace Unity.Netcode.Test.Unity.Netcode.Test
            {
            }";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);

            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));

            var registrationSource = results.GeneratedSources
                .FirstOrDefault(s => s.HintName.Contains("GhostComponentSerializerCollection"));
            Assert.IsNotNull(registrationSource, "Expected GhostComponentSerializerCollection to be generated");

            var registrationText = registrationSource!.SyntaxTree.GetText().ToString();
            Assert.That(registrationText, Does.Contain("ComponentType.ReadWrite<global::Unity.Netcode.Test.SomeInput>"));
            Assert.That(registrationText, Does.Contain("ComponentType.ReadWrite<global::Unity.Netcode.InputBufferData<global::Unity.Netcode.Test.SomeInput>>"));
            Assert.That(registrationText, Does.Not.Match(@"ComponentType\.ReadWrite<Unity\.Netcode\.Test\.SomeInput>"),
                "Unqualified type names are ambiguous inside AssemblyName.Generated when a nested namespace duplicates the assembly name");
            Assert.That(registrationText, Does.Not.Match(@"ComponentType\.ReadWrite<global::Unity\.Netcode\.InputBufferData<Unity\.Netcode\.Test\.SomeInput>"),
                "Input buffer generic arguments must also be global-qualified");
            Assert.That(registrationText, Does.Not.Match(@"ComponentType\.ReadWrite<InputBufferData<Unity\.Netcode\.Test\.SomeInput>"),
                "Input buffer generic arguments must also be global-qualified");

            Assert.AreEqual(0, registrationSource.SyntaxTree.GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error),
                registrationSource.SyntaxTree.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error)?.GetMessage());
        }

        [Test]
        public void SourceGenerator_RPC_DontSerializeForCommand()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            namespace Unity.Test
            {
                public struct MyRpcType : IRpcCommand
                {
                    public int y;
                    public int x;
                    [DontSerializeForCommand] public int z;

                    // will not be serialized due to not having a set method
                    public int area => return x*y;

                    private int w;
                    public int W {
                        get => return w;
                        set => w = value;
                    }

                    // will not be, as private set.
                    public int W2 { get; private set; }

                    [DontSerializeForCommand]
                    public int myProperty {
                        get => return z;
                        set => z = value;
                    }
                }
            }
            ";
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.Candidates.Count);

            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.IsNotNull(results);
            var errors = results.Diagnostics.Where(m => m.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.IsEmpty(errors);

            var syntaxTree = results.GeneratedSources[0].SyntaxTree;

            var commandSerializerSyntax = syntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(node => node.Identifier.ValueText == "Serialize");
            Assert.IsNotNull(commandSerializerSyntax);
            Assert.AreEqual(1, commandSerializerSyntax.Count());
            foreach (var serializerMethod in commandSerializerSyntax)
                Assert.AreEqual(3,
                    serializerMethod.GetText().Lines.Where((line => line.ToString().Contains("data."))).Count());

            var commandDeserializerSyntax = syntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(node => node.Identifier.ValueText == "Deserialize");
            Assert.IsNotNull(commandSerializerSyntax);
            Assert.AreEqual(1, commandDeserializerSyntax.Count());
            foreach (var serializerMethod in commandDeserializerSyntax)
                Assert.AreEqual(3,
                    serializerMethod.GetText().Lines.Where((line => line.ToString().Contains("data."))).Count());
        }

        [Test]
        public void SourceGenerator_ChangeMaskIncreaseCorrectly()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;
            namespace Unity.Netcode
            {
                public struct TestLargeNumberOfFields : IComponentData
                {
[GhostField] public int Value1;
[GhostField] public int Value2;
[GhostField] public int Value3;
[GhostField] public int Value4;
[GhostField] public int Value5;
[GhostField] public int Value6;
[GhostField] public int Value7;
[GhostField] public int Value8;
[GhostField] public int Value9;
[GhostField] public int Value11;
[GhostField] public int Value12;
[GhostField] public int Value13;
[GhostField] public int Value14;
[GhostField] public int Value15;
[GhostField] public int Value16;
[GhostField] public int Value17;
[GhostField] public int Value18;
[GhostField] public int Value19;
[GhostField] public int Value21;
[GhostField] public int Value22;
[GhostField] public int Value23;
[GhostField] public int Value24;
[GhostField] public int Value25;
[GhostField] public int Value26;
[GhostField] public int Value27;
[GhostField] public int Value28;
[GhostField] public int Value29;
[GhostField] public int Value31;
[GhostField] public int Value32;
[GhostField] public int Value33;
[GhostField] public int Value34;
[GhostField] public int Value35;
[GhostField] public int Value36;
[GhostField] public int Value37;
[GhostField] public int Value38;
[GhostField] public int Value39;
[GhostField] public int Value41;
[GhostField] public int Value42;
[GhostField] public int Value43;
[GhostField] public int Value44;
[GhostField] public int Value45;
[GhostField] public int Value46;
[GhostField] public int Value47;
[GhostField] public int Value48;
[GhostField] public int Value49;
[GhostField] public int Value51;
[GhostField] public int Value52;
[GhostField] public int Value53;
[GhostField] public int Value54;
[GhostField] public int Value55;
[GhostField] public int Value56;
[GhostField] public int Value57;
[GhostField] public int Value58;
[GhostField] public int Value59;
[GhostField] public int Value51;
[GhostField] public int Value52;
[GhostField] public int Value53;
[GhostField] public int Value54;
[GhostField] public int Value55;
[GhostField] public int Value56;
[GhostField] public int Value57;
[GhostField] public int Value58;
[GhostField] public int Value59;
[GhostField] public int Value61;
[GhostField] public int Value62;
[GhostField] public int Value63;
[GhostField] public int Value64;
[GhostField] public int Value65;
[GhostField] public int Value66;
[GhostField] public int Value67;
[GhostField] public int Value68;
[GhostField] public int Value69;
[GhostField] public int Value71;
[GhostField] public int Value72;
[GhostField] public int Value73;
[GhostField] public int Value74;
[GhostField] public int Value75;
[GhostField] public int Value76;
[GhostField] public int Value77;
[GhostField] public int Value78;
[GhostField] public int Value79;
[GhostField] public int Value81;
[GhostField] public int Value82;
[GhostField] public int Value83;
[GhostField] public int Value84;
[GhostField] public int Value85;
[GhostField] public int Value86;
[GhostField] public int Value87;
[GhostField] public int Value88;
[GhostField] public int Value89;
[GhostField] public int Value91;
[GhostField] public int Value92;
[GhostField] public int Value93;
[GhostField] public int Value94;
[GhostField] public int Value95;
[GhostField] public int Value96;
[GhostField] public int Value97;
[GhostField] public int Value98;
[GhostField] public int Value99;
                }
            }";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            var diagnostics = results.Diagnostics;
            Assert.AreEqual(0, diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));

            //There should be three increments for the change mask i
            var text = results.GeneratedSources[0].SourceText.ToString();
            Assert.IsTrue(text.Contains("CopyToChangeMask(changeMaskData, changeMask, startOffset + 0, 32)"));
            Assert.IsTrue(text.Contains("CopyToChangeMask(changeMaskData, changeMask, startOffset + 32, 32)"));
            Assert.IsTrue(text.Contains("CopyToChangeMask(changeMaskData, changeMask, startOffset + 64, 32)"));
            Assert.IsTrue(text.Contains("CopyToChangeMask(changeMaskData, changeMask, startOffset + 96, 3)"));

            Assert.IsTrue(text.Contains("CopyFromChangeMask(changeMaskData, startOffset, ChangeMaskBits)"));
            Assert.IsTrue(text.Contains("CopyFromChangeMask(changeMaskData, startOffset + 32, ChangeMaskBits - 32)"));
            Assert.IsTrue(text.Contains("CopyFromChangeMask(changeMaskData, startOffset + 64, ChangeMaskBits - 64)"));
            Assert.IsTrue(text.Contains("CopyFromChangeMask(changeMaskData, startOffset + 96, ChangeMaskBits - 96)"));
        }

        [Test]
        public void SourceGenerator_UseGenericAndInheritedInterfaces()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            public interface MyComponentData : IComponentData
            {
            }
            public interface MyCommandData : ICommandData
            {
            }
            public interface MyRpc : IRpcCommand
            {
            }
            public interface MyComponent<T> : IComponentData where T: unmanaged
            {
            }
            public interface MyCommand<T> : ICommandData where T: unmanaged
            {
            }
            public interface MyRpc<T> : IRpcCommand where T: unmanaged
            {
            }

            public struct Comp : MyComponentData
            {
                [GhostField] public int myField
            }
            public struct Comm : MyCommandData
            {
                [GhostField] public uint Tick {get;set;}
                [GhostField] public int myField
            }
            public struct CommT : MyCommand<int>
            {
                [GhostField] public uint Tick {get;set;}
                [GhostField] public int myField
            }
            public struct CompT : MyComponent<int>
            {
                [GhostField] public int myField
            }
            public struct Rpc : MyRpc
            {
                public int myField
            }
            public struct RpcT : MyRpc<int>
            {
                public int myField
            }
            ";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));
            Assert.AreEqual(9, results.GeneratedSources.Length);
        }

        [Test]
        public void SourceGenerator_PrivateStructAndClassAreDetected()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            private struct Comp : IComponentData
            {
                [GhostField] public int myField
            }
            private struct Buf : IBufferElementData
            {
                [GhostField] public int myField
            }
            private struct Comm : ICommandData
            {
                public uint Tick {get;set;}
                public int myField
            }
            private struct Rpc : IRpcCommand
            {
                public int myField
            }
            ";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));
            Assert.AreEqual(5, results.GeneratedSources.Length);
        }

        [Test]
        public void SourceGenerator_ApprovalRpcFunctionIsGenerated()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            public struct Approve : IApprovalRpcCommand
            {
                public int Payload;
            }
            ";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));
            Assert.AreEqual(1, results.GeneratedSources.Length);
            var generatedRpcContents = results.GeneratedSources[0].SourceText.ToString();
            Assert.IsTrue(generatedRpcContents.Contains("ApproveSerializer"));
            Assert.IsTrue(generatedRpcContents.Contains("data.Payload"));
            Assert.IsTrue(generatedRpcContents.Contains("ApproveRpcCommandRequestSystem"));
        }

        [Test]
        public void SourceGenerator_CustomRpcCommandSerializerIsSkipped()
        {
            var testData = @"
            using Unity.Entities;
            using Unity.Netcode;

            namespace Unity.Netcode
            {
                public interface IRpcCommandSerializerFutureType {}
            }

            public struct SomeOtherStruct : IRpcCommandSerializerFutureType, IRpcCommand
            {}

            namespace SomeNamespace
            {
                public struct UserDefinedCustomApprovalSerializer : IApprovalRpcCommand, IRpcCommandSerializer<UserDefinedCustomApprovalSerializer>
                {
                    public void Serialize(ref DataStreamWriter writer, in RpcSerializerState state, in ServerApprovedConnection data) {}
                    public void Deserialize(ref DataStreamReader reader, in RpcDeserializerState state, ref ServerApprovedConnection data) {}

                    [BurstCompile(DisableDirectCall = true)]
                    [AOT.MonoPInvokeCallback(typeof(RpcExecutor.ExecuteDelegate))]
                    private static void InvokeExecute(ref RpcExecutor.Parameters parameters) { }

                    static readonly PortableFunctionPointer<RpcExecutor.ExecuteDelegate> InvokeExecuteFunctionPointer =
                        new PortableFunctionPointer<RpcExecutor.ExecuteDelegate>(InvokeExecute);
                    public PortableFunctionPointer<RpcExecutor.ExecuteDelegate> CompileExecute()
                    {
                        return InvokeExecuteFunctionPointer;
                    }
                }
            }
            ";

            var tree = CSharpSyntaxTree.ParseText(testData);
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));
            // Should skip UserDefinedCustomApprovalSerializer but include SomeOtherStruct codegen
            Assert.AreEqual(1, results.GeneratedSources.Length);
            var generatedRpcContents = results.GeneratedSources[0].SourceText.ToString();
            Assert.IsTrue(generatedRpcContents.Contains("Unity_Netcode_Test_Generated_SomeOtherStructSerializer"));
        }

        [Test]
        public void SourceGenerator_SizeOfStruct_IsCorrect()
        {
            var testData = @"
            using System;
            using Unity.Entities;
            using Unity.Netcode;

            public enum TT : byte
            {
                Value
            }
            public struct Data_1
            {
                public byte Value;
            }
            public struct Data_1_1
            {
                public bool Value;
            }
            public struct Data_1_2
            {
                public TT Value;
            }
            public struct Data_2
            {
                public short Value;
            }
            public struct Data_3
            {
                public byte Value1;
                public byte Value2;
                public byte Value2;
            }
            public struct Data_4
            {
                public int Value;
            }
            public struct Data_4_1
            {
                public float Value;
            }
            public struct Data_8
            {
                public long Value;
            }
            public struct Data_8_1
            {
                public double Value;
            }
            public struct Data_8_2
            {
                public IntPtr Value;
            }

            public struct Data_16
            {
                public byte Value1;
                public int Value2;
                public long Value2;
            }
            public struct Data_16_1
            {
                public byte Value1;
                public Data_3 Value2;
                public Data_8 Value3;
            }
            public struct Data_24
            {
                public int Value1;
                public long Value2;
                public byte Value3;
            }
            public struct Data_48
            {
                public Data_16 Value1;
                public Data_4 Value2;
                public Data_24 Value3;
            }
            ";
            var tree = CSharpSyntaxTree.ParseText(testData);
            var compilation = GeneratorTestHelpers.CreateCompilation(tree);
            var data_types = new[]
            {
                ("Data_1", 1,1),
                ("Data_1_1", 1,1),
                ("Data_1_2", 1,1),
                ("Data_2", 2,2),
                ("Data_3", 3,1),
                ("Data_4", 4,4),
                ("Data_4_1", 4,4),
                ("Data_8", 8,8),
                ("Data_8_1",8,8),
                ("Data_8_2",8,8),
                ("Data_24", 24, 8),
                ("Data_16", 16, 8),
                ("Data_16_1", 16, 8),
                ("Data_48", 48, 8)
            };
            foreach (var e in data_types)
            {
                var symbol = compilation.GetSymbolsWithName(e.Item1).First() as ITypeSymbol;
                var (size, aligment) = FixedListUtils.CalculateStructSizeOf(symbol);
                Assert.AreEqual(e.Item2, size);
                Assert.AreEqual(e.Item3, aligment);
            }
        }

        [Test]
        public void SourceGenerator_SizeOfStruct_DontCrash()
        {
            var testData = @"
            using System;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;
            using Unity.Collections;

            struct RpcFixedListData
            {
                public int Value1;
                public float Value2;
                public float3 Value3;
            }
            ";
            var tree = CSharpSyntaxTree.ParseText(testData);
            var compilation = GeneratorTestHelpers.CreateCompilation(tree);
            var symbol = compilation.GetSymbolsWithName("RpcFixedListData").First() as ITypeSymbol;
            var (size, aligment) = FixedListUtils.CalculateStructSizeOf(symbol);
            Assert.AreEqual(20, size);
            Assert.AreEqual(4, aligment);
        }

        [Test]
        public void TypeDescription_StableHash_IsPinnedAndFollowsEquality()
        {
            var description = new TypeDescription
            {
                TypeFullName = "Unity.Mathematics.float3",
                Key = "float3",
                Attribute = new TypeAttribute { quantization = -1, subtype = 0, smoothing = 0 }
            };

            // This hash names generated serializer types and their files, so it has to be identical
            // on every compile, not just within one process. The pinned value catches a regression to
            // GetHashCode(), which CoreCLR seeds per process.
            Assert.AreEqual(0x6B3EE5602F6D4673UL, description.GetStableHash());

            // TypeFullName is not part of Equals, so it must not change the hash either.
            var sameDescription = description;
            sameDescription.TypeFullName = "Some.Other.Name";
            Assert.AreEqual(description, sameDescription);
            Assert.AreEqual(description.GetStableHash(), sameDescription.GetStableHash());

            var quantized = description;
            quantized.Attribute.quantization = 1000;
            Assert.AreNotEqual(description, quantized);
            Assert.AreNotEqual(description.GetStableHash(), quantized.GetStableHash());
        }

        [Test]
        public void SourceGenerator_FixedList_SequentialRequirement()
        {
            var testData = @"
            using System;
            using System.Runtime.InteropServices;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Collections;

            [StructLayout(LayoutKind.Explicit)]
            internal struct Data // Note that we support internal!
            {
                public int Value1;
                public int Value2;
            }
            public struct Component : IComponentData
            {
                [GhostField]public FixedList32Bytes<Data> Value;
            }
            ";
            var tree = CSharpSyntaxTree.ParseText(testData);
            var compilation = GeneratorTestHelpers.CreateCompilation(tree);
            var symbol = (ITypeSymbol)compilation.GetSymbolsWithName("Component").First();
            Assert.IsNotNull(symbol);
            var valueSymbol = symbol.GetMembers().OfType<IFieldSymbol>().First()!;
            Assert.IsNotNull(valueSymbol);
            Assert.IsTrue((valueSymbol.Type as INamedTypeSymbol)!.IsGenericType);
            Assert.IsTrue((valueSymbol.Type as INamedTypeSymbol)!.TypeArguments.Length == 1);
            Assert.IsTrue((valueSymbol.Type as INamedTypeSymbol)!.TypeArguments[0].IsUnmanagedType);
            var diagnostic = FixedListUtils.VerifyFixedListStructRequirement((valueSymbol.Type as INamedTypeSymbol)?.TypeArguments[0]);
            Assert.IsNotNull(diagnostic);
            Assert.AreEqual(DiagnosticSeverity.Error, diagnostic.Severity);
        }
        [Test]
        public void SourceGenerator_FixedList_CapacityAttribute()
        {
            var testData = @"
            using System;
            using System.Runtime.InteropServices;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Collections;

            public struct Component : IComponentData
            {
                [GhostFixedListCapacity(Capacity=32)]
                [GhostField]public FixedList512Bytes<float> Value;
            }
            public struct Command : ICommandData
            {
                [GhostFixedListCapacity(Capacity=32)]
                [GhostField]public FixedList512Bytes<float> Value;
            }
            public struct Rpc : IRpcCommand
            {
                [GhostFixedListCapacity(Capacity=32)]
                public FixedList4096Bytes<byte> Value;
            }
            public struct Input : IInputComponentData
            {
                [GhostFixedListCapacity(Capacity=32)]
                [GhostField]public FixedList512Bytes<float> Value;
            }
            public struct Buffer : IBufferElementData
            {
                [GhostFixedListCapacity(Capacity=32)]
                [GhostField]public FixedList512Bytes<float> Value;
            }
            public struct Invalid : IComponentData
            {
                [GhostFixedListCapacity(Capacity=128)]
                [GhostField]public FixedList512Bytes<float> Value;
            }
            ";
            LogAssert.IgnoreFailingLogs = true;
            var tree = CSharpSyntaxTree.ParseText(testData);
            GeneratorRunResult results = default;
            Assert.DoesNotThrow(() =>
            {
                results = GeneratorTestHelpers.RunGenerators(tree);
            });
            var warnings =  results.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Error).ToArray();
            Assert.AreEqual(2, warnings.Length);
            Assert.IsTrue(warnings[0].GetMessage().StartsWith("Invalid GhostFixedListCapacity attribute present on Invalid.Value of type Unity.Collections.FixedList512Bytes<float>. The maximum allowed capacity for a fixed list must bet less or equal than 64 elements."));
            Assert.IsTrue(warnings[1].GetMessage().StartsWith("Invalid.Value of type Unity.Collections.FixedList512Bytes<float> has a capacity greater than 64 elements. Replicated fixed lists can contain at most 64 elements. If the capacity exceed, please use the GhostFixedListCapacity attribute to constrain the maximum allowed length of the list."));
        }

        //qpproximated test
        [Test]
        public void SourceGenerator_Log2NumBits_Correct()
        {
            Assert.AreEqual(32, CodeGenerator.lzcnt(0));
            Assert.AreEqual(31, CodeGenerator.lzcnt(1));
            for (int i = 1; i < 32; ++i)
                Assert.AreEqual(31-i, CodeGenerator.lzcnt(1u<<i));
            //try some random values
            Assert.AreEqual(8, CodeGenerator.lzcnt((uint)((1<<23)+ 0x048482)));
        }
        [Test]
        public void SourceGenerator_FixedList_Capped()
        {
            var testData = @"
            using System;
            using System.Runtime.InteropServices;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Collections;

            public struct Component : IComponentData
            {
                [GhostField]public FixedList512Bytes<float> Value;
            }
            public struct Command : ICommandData
            {
                [GhostField]public FixedList512Bytes<float> Value;
            }
            public struct Rpc : IRpcCommand
            {
                public FixedList4096Bytes<byte> Value;
            }
            public struct Input : IInputComponentData
            {
                [GhostField]public FixedList512Bytes<float> Value;
            }
            public struct Buffer : IBufferElementData
            {
                [GhostField]public FixedList512Bytes<float> Value;
            }
            ";
            LogAssert.IgnoreFailingLogs = true;
            var tree = CSharpSyntaxTree.ParseText(testData);
            GeneratorRunResult results = default;
            Assert.DoesNotThrow(() =>
            {
                results = GeneratorTestHelpers.RunGenerators(tree);
            });
            var warnings =  results.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Error).ToArray();
            Assert.AreEqual(8, warnings.Length);
            Assert.IsTrue(warnings[0].GetMessage().StartsWith("Input.Value of type Unity.Collections.FixedList512Bytes<float> has a capacity greater than 64 elements"));
            Assert.IsTrue(warnings[1].GetMessage().StartsWith("Input.Value of type Unity.Collections.FixedList512Bytes<float> has a capacity greater than 64 elements"));
            Assert.IsTrue(warnings[2].GetMessage().StartsWith("Input.Value of type Unity.Collections.FixedList512Bytes<float> has a capacity greater than 64 elements"));
            Assert.IsTrue(warnings[3].GetMessage().StartsWith("Component.Value of type Unity.Collections.FixedList512Bytes<float> has a capacity greater than 64 elements"));
            Assert.IsTrue(warnings[4].GetMessage().StartsWith("Command.Value of type Unity.Collections.FixedList512Bytes<float> has a capacity greater than 64 elements"));
            Assert.IsTrue(warnings[5].GetMessage().StartsWith("Buffer.Value of type Unity.Collections.FixedList512Bytes<float> has a capacity greater than 64 elements"));
            Assert.IsTrue(warnings[6].GetMessage().StartsWith("Command.Value of type Unity.Collections.FixedList512Bytes<float> has a capacity greater than 64 elements"));
            Assert.IsTrue(warnings[7].GetMessage().StartsWith("Rpc.Value of type Unity.Collections.FixedList4096Bytes<byte> has a capacity greater than 1024 elements"));
        }

        [Test]
        public void SourceGenerator_FixedList_InSnapshot()
        {
            var testData = @"
            using Unity.Collections;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            public struct Data
            {
                public int Value1;
                public int Value2;
                [GhostField(SendData = false)]public int Value3;
                [GhostField(Quantization=100)]public float Value4;
            }
            public struct Primitive : IComponentData
            {
                [GhostField]public ulong Value1;
                [GhostField]public byte Value2;
                [GhostField]public double Value3;
                [GhostField(Quantization = 1000)]public FixedList32Bytes<float> Value4;
            }
            public struct WithStruct : IComponentData
            {
                [GhostField]public int Value1;
                [GhostField]public int Value2;
                [GhostField]public int Value3;
                [GhostField(Quantization = 1000)]public FixedList32Bytes<Data> Value4;
            }
            public struct WithNested : IComponentData
            {
                [GhostField]public int Value1;
                [GhostField]public int Value2;
                [GhostField]public int Value3;
                [GhostField(Quantization = 1000)]public Nested Value4;

                public struct Nested
                {
                    public int Value1;
                    public int Value2;
                    public FixedList32Bytes<Data> FixedList;
                    public int Value4;
                    public int Value5;
                }
            }
            ";

            var tree = CSharpSyntaxTree.ParseText(testData);
            GeneratorRunResult results = default;
            Assert.DoesNotThrow(() =>
            {
                results = GeneratorTestHelpers.RunGenerators(tree);
            });
            Assert.AreEqual(0, results.Diagnostics.Count(d=>d.Severity >= DiagnosticSeverity.Error));
            //3 serializer, 3 helpers, 2 structs, 1 registration system
            Assert.AreEqual(9, results.GeneratedSources.Length);
            //check that the serializer actually contains the fixed list structs we expect
            //primitive should not have any additional helper structs
            //and the accessors are all via [i]

            Assert.IsTrue(results.GeneratedSources[0].SyntaxTree.FilePath.EndsWith("Single_GhostElement.cs"));
            Assert.IsTrue(results.GeneratedSources[1].SyntaxTree.FilePath.EndsWith("Primitive_Value4_GhostData.cs"));
            Assert.IsTrue(results.GeneratedSources[2].SyntaxTree.FilePath.EndsWith("PrimitiveSerializer.cs"));
            Assert.IsTrue(results.GeneratedSources[3].SyntaxTree.FilePath.EndsWith("Data_GhostElement.cs"));
            Assert.IsTrue(results.GeneratedSources[4].SyntaxTree.FilePath.EndsWith("WithStruct_Value4_GhostData.cs"));
            Assert.IsTrue(results.GeneratedSources[5].SyntaxTree.FilePath.EndsWith("WithStructSerializer.cs"));
            Assert.IsTrue(results.GeneratedSources[6].SyntaxTree.FilePath.EndsWith("Nested_FixedList_GhostData.cs"));
            Assert.IsTrue(results.GeneratedSources[7].SyntaxTree.FilePath.EndsWith("WithNestedSerializer.cs"));

            var structs = results.GeneratedSources[1].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>().ToArray();
            Assert.AreEqual(1, structs.Length);
            var ghostFieldHash = structs[0].Identifier.ValueText.Substring(0, structs[0].Identifier.ValueText.IndexOf("Primitive"));
            Assert.IsTrue(structs[0].Identifier.ValueText.EndsWith("_Primitive_Value4"));
            Assert.AreEqual("Capacity", structs[0].Members.OfType<FieldDeclarationSyntax>().First().Declaration.Variables[0].Identifier.Value?.ToString());
            Assert.AreEqual("7", structs[0].Members.OfType<FieldDeclarationSyntax>().First().Declaration.Variables[0].Initializer?.Value.ToString());
            structs = results.GeneratedSources[2].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>().ToArray();
            Assert.IsNotNull(structs[0].Modifiers.FirstOrDefault(m=>m.ValueText == "partial"));
            Assert.AreEqual("Snapshot", structs[1].Identifier.ValueText);
            Assert.Contains($"{ghostFieldHash}Primitive_Value4", structs[1].Members.OfType<FieldDeclarationSyntax>().Select(m=>m.Declaration.Type.ToString()).ToArray());

            //structured data must have the additional helper struct
            //with proper this[] indexers
            structs = results.GeneratedSources[3].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .ToArray();
            Assert.AreEqual(3, structs.Length);
            CollectionAssert.AreEquivalent(structs[0].Members.OfType<FieldDeclarationSyntax>().Select(f=>f.Declaration.Variables[0].Identifier.ValueText).ToArray(),
                new string[]{"Value1", "Value2", "Value4"});
            Assert.IsTrue(structs[0].Identifier.ValueText.EndsWith("_Data"));
            ghostFieldHash = structs[0].Identifier.ValueText.Substring(0, structs[0].Identifier.ValueText.IndexOf("_Data"));
            Assert.AreEqual($"{ghostFieldHash}_Data", structs[0].Identifier.ValueText);
            structs = results.GeneratedSources[4].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .ToArray();
            Assert.AreEqual($"{ghostFieldHash}_WithStruct_Value4", structs[0].Identifier.ValueText);
            Assert.AreEqual("Capacity", structs[0].Members.OfType<FieldDeclarationSyntax>().First()!.Declaration.Variables[0].Identifier.Value?.ToString());
            Assert.AreEqual("1", structs[0].Members.OfType<FieldDeclarationSyntax>().First()!.Declaration.Variables[0].Initializer?.Value.ToString());
            structs = results.GeneratedSources[5].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>().ToArray();
            Assert.IsNotNull(structs[0].Modifiers.FirstOrDefault(m=>m.ValueText == "partial"));
            Assert.AreEqual("Snapshot", structs[1].Identifier.ValueText);
            Assert.Contains($"{ghostFieldHash}_WithStruct_Value4", structs[1].Members.OfType<FieldDeclarationSyntax>().Select(m=>m.Declaration.Type.ToString()).ToArray());

            //nested should also have additional helper struct and the the right indexer
            structs = results.GeneratedSources[6].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .ToArray();
            Assert.AreEqual($"{ghostFieldHash}_WithNested_Nested_FixedList", structs[0].Identifier.ValueText);
            Assert.AreEqual("Capacity", structs[0].Members.OfType<FieldDeclarationSyntax>().First().Declaration.Variables[0].Identifier.Value?.ToString());
            Assert.AreEqual("1", structs[0].Members.OfType<FieldDeclarationSyntax>().First().Declaration.Variables[0].Initializer?.Value.ToString());
            Assert.IsNotNull(structs[0].Modifiers.FirstOrDefault(m=>m.ValueText == "partial"));
            structs = results.GeneratedSources[7].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .ToArray();
            Assert.AreEqual("Snapshot", structs[1].Identifier.ValueText);
            Assert.Contains($"{ghostFieldHash}_WithNested_Nested_FixedList", structs[1].Members.OfType<FieldDeclarationSyntax>().Select(m=>m.Declaration.Type.ToString()).ToArray());
        }

        [Test]
        public void SourceGenerator_FixedList_Aggregation([Values]bool useAggregation)
        {
            var testData = $@"
            using Unity.Collections;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            public struct Field
            {{
                public int Value1;
                public int Value2;
                public int Value3;
                public FixedList32Bytes<float> List;
            }}
            public struct Aggregated : IComponentData
            {{
                [GhostField(Quantization=1000, Composite={useAggregation.ToString().ToLower()})]public Field Value;
            }}";

            var tree = CSharpSyntaxTree.ParseText(testData);
            GeneratorRunResult results = default;
            Assert.DoesNotThrow(() =>
            {
                results = GeneratorTestHelpers.RunGenerators(tree);
            });
            Assert.AreEqual(0, results.Diagnostics.Count(d=>d.Severity >= DiagnosticSeverity.Error));
            //1 serializer, 2 helpers, 1 registration system
            Assert.AreEqual(4, results.GeneratedSources.Length);
            //check that the serializer actually contains the fixed list structs we expect
            //primitive should not have any additional helper structs
            //and the accessors are all via [i]

            Assert.IsTrue(results.GeneratedSources[0].SyntaxTree.FilePath.EndsWith("Single_GhostElement.cs"));
            Assert.IsTrue(results.GeneratedSources[1].SyntaxTree.FilePath.EndsWith("Field_List_GhostData.cs"));
            Assert.IsTrue(results.GeneratedSources[2].SyntaxTree.FilePath.EndsWith("AggregatedSerializer.cs"));

            var structs = results.GeneratedSources[1].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>().ToArray();
            Assert.AreEqual("Capacity", structs[0].Members.OfType<FieldDeclarationSyntax>().First().Declaration.Variables[0].Identifier.Value?.ToString());
            Assert.AreEqual("7", structs[0].Members.OfType<FieldDeclarationSyntax>().First().Declaration.Variables[0].Initializer?.Value.ToString());

            structs = results.GeneratedSources[2].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>().ToArray();
            var maskBits = results.GeneratedSources[2].SyntaxTree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>()
                .First(t => t.Declaration.Variables[0].Identifier.ValueText == "ChangeMaskBits");
            var equalsValueClauseSyntax = maskBits.Declaration.Variables[0].Initializer;
            Assert.IsNotNull(equalsValueClauseSyntax);
            var expectedBits = useAggregation ? 3 : 6;
            Assert.AreEqual($"{expectedBits}", equalsValueClauseSyntax!.Value.ToString());
        }

        [Test]
        public void SourceGenerator_FixedList_Commands()
        {
            var testData = @"
            using Unity.Collections;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            internal struct Data // Note that we support internal!
            {
                public int Value1;
                public float Value2;
            }
            internal struct Nested
            {
                public int Value1;
                public FixedList32Bytes<Data> Value2;
            }

            public struct PrimitiveRpc : IRpcCommand
            {
                public float Value1;
                public FixedList32Bytes<float> Value;
            }
            public struct StructRpc : IRpcCommand
            {
                public float Value1;
                public FixedList32Bytes<Data> Value;
            }
            public struct NestedRpc : IRpcCommand
            {
                public float Value1;
                public Nested Value2;
            }

            public struct PrimitiveCmd : ICommandData
            {
                public float Value1;
                public FixedList32Bytes<float> Value2;
            }
            public struct StructCmd : ICommandData
            {
                public float Value1;
                public FixedList32Bytes<Data> Value2;
            }
            public struct NestedCmd : ICommandData
            {
                public float Value1;
                public Nested Value2;
            }
            ";

            var tree = CSharpSyntaxTree.ParseText(testData);
            GeneratorRunResult results = default;
            Assert.DoesNotThrow(() =>
            {
                results = GeneratorTestHelpers.RunGenerators(tree);
            });
            Assert.AreEqual(0, results.Diagnostics.Count(d=>d.Severity >= DiagnosticSeverity.Error));
            //2 helpers, 6 rpc serializer
            Assert.AreEqual(8, results.GeneratedSources.Length);
            //We expect to have 1 helper for Data and one helper for float (silly I know, we can generate directly)
            results.GeneratedSources[0].SyntaxTree.FilePath.EndsWith("_System_Single_CmdSerializer_CommandHelper");
            results.GeneratedSources[1].SyntaxTree.FilePath.EndsWith("_PrimitiveCmdCommandSerializer");
            results.GeneratedSources[2].SyntaxTree.FilePath.EndsWith("Unity_Netcode_Test_Generated_Data_CmdSerializer_CommandHelper");
            results.GeneratedSources[3].SyntaxTree.FilePath.EndsWith("_StructCmdCommandSerializer");
            results.GeneratedSources[4].SyntaxTree.FilePath.EndsWith("_NestedCmdCommandSerializer");
            results.GeneratedSources[5].SyntaxTree.FilePath.EndsWith("_PrimitiveRpcCommandSerializer");
            results.GeneratedSources[6].SyntaxTree.FilePath.EndsWith("Unity_Netcode_Test_Generated_Data_CmdSerializer_CommandHelper");
            results.GeneratedSources[7].SyntaxTree.FilePath.EndsWith("_StructRpcCommandSerializer");

            results.GeneratedSources[7].HintName.EndsWith("_NestedRpcCommandSerializer");
        }

        [Test, Description("Limitation: You cannot DIRECTLY put one FixedList inside another FixedList, but you can if you use a wrapper struct.")]
        public void SourceGenerator_Nested_FixedLists_Errs()
        {
            var testData = @"
            using Unity.Collections;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            internal struct Data // Note that we support internal!
            {
                public byte Value1;
            }
            public struct StructRpc : IRpcCommand
            {
                public FixedList512Bytes<FixedList32Bytes<Data>> NestedFL; // Expect not supported.
                public FixedList512Bytes<NestedFL> NestedFL; // Expect supported.
                public struct NestedFL { public FixedList32Bytes<Data> Value; }
            }
            public struct StructCmd : ICommandData
            {
                public FixedList512Bytes<FixedList32Bytes<Data>> NestedFL;
                public FixedList512Bytes<NestedFL> NestedFL; // Expect supported.
                public struct NestedFL { public FixedList32Bytes<Data> Value; }
            }
            public struct StructComp : IComponentData
            {
                [GhostField] public FixedList512Bytes<FixedList32Bytes<Data>> NestedFL;
                public FixedList512Bytes<NestedFL> NestedFL; // Expect supported.
                public struct NestedFL { public FixedList32Bytes<Data> Value; }
            }
            ";

            LogAssert.IgnoreFailingLogs = true;
            var tree = CSharpSyntaxTree.ParseText(testData);
            GeneratorRunResult results = default;
            Assert.DoesNotThrow(() =>
            {
                results = GeneratorTestHelpers.RunGenerators(tree);
            });
            var errors = results.Diagnostics.Where(d=>d.Severity >= DiagnosticSeverity.Error).ToArray();
            Assert.AreEqual(8, errors.Length);
            Assert.That(errors[0].GetMessage().Contains("Nested FixedLists are not directly supported! Add a struct to wrap the inner FixedList 'FixedList32Bytes' on 'Unity.Collections.FixedList512Bytes<Unity.Collections.FixedList32Bytes<Data>>'!"));
            Assert.That(errors[1].GetMessage().Contains("Unable to correctly generate code for FixedList element 'Unity.Collections.FixedList512Bytes<Unity.Collections.FixedList32Bytes<Data>>' on 'StructComp.NestedFL'!"));
            Assert.That(errors[2].GetMessage().Contains("Couldn't find the TypeDescriptor for GhostField 'Unity_Netcode_Test_Generated_StructComp.' the type Type:StructComp Key:StructComp (quantized=-1 composite=False smoothing=0 subtype=0) when processing StructComp!"));
            Assert.That(errors[3].GetMessage().Contains("Nested FixedLists are not directly supported! Add a struct to wrap the inner FixedList 'FixedList32Bytes' on 'Unity.Collections.FixedList512Bytes<Unity.Collections.FixedList32Bytes<Data>>'!"));
            Assert.That(errors[4].GetMessage().Contains("Unable to correctly generate code for FixedList element 'Unity.Collections.FixedList512Bytes<Unity.Collections.FixedList32Bytes<Data>>' on 'StructCmd.NestedFL'!"));
            Assert.That(errors[5].GetMessage().Contains("StructCmd.NestedFL of type Unity.Collections.FixedList512Bytes<StructCmd.NestedFL> has a capacity greater than 64 elements. Replicated fixed lists can contain at most 64 elements. If the capacity exceed, please use the GhostFixedListCapacity attribute to constrain the maximum allowed length of the list."));
            Assert.That(errors[6].GetMessage().Contains("Nested FixedLists are not directly supported! Add a struct to wrap the inner FixedList 'FixedList32Bytes' on 'Unity.Collections.FixedList512Bytes<Unity.Collections.FixedList32Bytes<Data>>'!"));
            Assert.That(errors[7].GetMessage().Contains("Unable to correctly generate code for FixedList element 'Unity.Collections.FixedList512Bytes<Unity.Collections.FixedList32Bytes<Data>>' on 'StructRpc.NestedFL'!"));
        }

        [Test]
        public void SourceGenerator_FixedBuffers()
        {
            var testData = @"
            using Unity.Collections;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            public unsafe struct Rpc : IRpcCommand
            {
                public fixed float Value[5];
            }
            public unsafe struct Command : ICommandData
            {
                public fixed float Value[5];
            }
            public unsafe struct Component : IComponentData
            {
                [GhostField(Quantization=1000)]public fixed float Value[5];
            }";

            var tree = CSharpSyntaxTree.ParseText(testData);
            GeneratorRunResult results = default;
            Assert.DoesNotThrow(() =>
            {
                results = GeneratorTestHelpers.RunGenerators(tree);
            });
            Assert.AreEqual(0, results.Diagnostics.Count(d=>d.Severity >= DiagnosticSeverity.Error));
            Assert.AreEqual(4, results.GeneratedSources.Length);

            //check that the serializer actually contains the fixed list structs we expect
            //primitive should not have any additional helper structs
            //and the accessors are all via [i]
            var methods = results.GeneratedSources[2].SyntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .ToArray();
            for (int i = 0; i < 5; ++i)
            {
                Assert.IsTrue(methods[1].Body!.Statements[i].ToString().Contains($"data.ValueRef({i}) ="));
                Assert.IsTrue(methods[2].Body!.Statements[i].ToString().Contains($"data.ValueRef({i})"));
                Assert.IsTrue(methods[2].Body!.Statements[i].ToString().Contains($"baseline.ValueRef({i})"));
            }
            methods = results.GeneratedSources[3].SyntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .ToArray();
            for (int i = 0; i < 5; ++i)
            {
                Assert.IsTrue(methods[0].Body!.Statements[i].ToString().Contains($"data.ValueRef({i})"));
                Assert.IsTrue(methods[1].Body!.Statements[i].ToString().Contains($"data.ValueRef({i}) ="));
            }

            var snapshotDataSyntax = results.GeneratedSources[0].SyntaxTree.GetRoot().DescendantNodes().OfType<StructDeclarationSyntax>()
                .First(node => node.Identifier.ValueText == "Snapshot");
            var members = snapshotDataSyntax.Members.OfType<FieldDeclarationSyntax>().ToArray();
            Assert.AreEqual(5, members.Length);
            for (int i = 0; i < 5; ++i)
            {
                Assert.AreEqual("float", members[i].Declaration.Type.ToString());
                Assert.AreEqual($"Value_{i}", members[i].Declaration.Variables[0].Identifier.Text);
            }
            methods = results.GeneratedSources[0].SyntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .ToArray();
            Assert.IsNotNull(methods);
            for (int i = 0; i < 5; ++i)
            {
                //copyto
                Assert.IsTrue(methods[1].Body!.Statements[i].ToString().Contains($"component.ValueRef({i})"));
                Assert.IsTrue(methods[0].Body!.Statements[i].ToString().Contains($"snapshot.Value_{i} ="));
                //copyfrom
                Assert.IsTrue(methods[1].Body!.Statements[i].ToString().Contains($"component.ValueRef({i})"));
                Assert.IsTrue(methods[1].Body!.Statements[i].ToString().Contains($"snapshotBefore.Value_{i}"));
                //restore
                Assert.IsTrue(methods[2].Body!.Statements[i].ToString().Contains($"component.ValueRef({i})"));
                Assert.IsTrue(methods[2].Body!.Statements[i].ToString().Contains($"backup.ValueRef({i})"));
                //changemask
                Assert.IsTrue(methods[4].Body!.Statements[1+i].ToString().Contains($"snapshot.Value_{i}"));
                Assert.IsTrue(methods[4].Body!.Statements[1+i].ToString().Contains($"baseline.Value_{i}"));
                //serialize
                Assert.IsTrue(methods[5].Body!.Statements[1+i].ToString().Contains($"snapshot.Value_{i}"));
                Assert.IsTrue(methods[5].Body!.Statements[1+i].ToString().Contains($"baseline.Value_{i}"));
                //serialize combined
                Assert.IsTrue(methods[6].Body!.Statements[1+2*i].ToString().Contains($"snapshot.Value_{i}"));
                Assert.IsTrue(methods[6].Body!.Statements[1+2*i].ToString().Contains($"baseline.Value_{i}"));
                //deserialize
                Assert.IsTrue(methods[7].Body!.Statements[1+i].ToString().Contains($"snapshot.Value_{i}"));
                Assert.IsTrue(methods[7].Body!.Statements[1+i].ToString().Contains($"baseline.Value_{i}"));
            }
        }

        [Test]
        public void SourceGenerator_ReplicatedPropertyNotCauseStackException()
        {
            var testData = @"
            using Unity.Collections;
            using Unity.Entities;
            using Unity.Netcode;
            using Unity.Mathematics;

            public struct NestedProperty
            {
                private int _value;
                public int Value1 {get =>_value; set => _value = value;}
            }
            public struct NonReplicatedComponent : IComponentData
            {
                [GhostField]public NestedProperty Value;
                public int Value1 {get;set;}
                public float3 Value2 {get;set;}
            }
            [GhostComponentVariation(typeof(NonReplicatedComponent))]
            public struct Variant
            {
                [GhostField]public int Value1 {get;set;}
                [GhostField]public float3 Value2 {get;set;}
            }
            ";

            var tree = CSharpSyntaxTree.ParseText(testData);
            Assert.DoesNotThrow(() =>
            {
                GeneratorTestHelpers.RunGenerators(tree);
            });
        }


        [Test]
        public void SourceGenerator_GhostFieldHash_Differs()
        {
            string GetTestCode(string toTest)
            {
                var testData = $@"
                using Unity.Entities;
                using Unity.Netcode;

                public struct Composite
                {{
                    public int a;
                    public int b;
                }}

                public struct Composite2
                {{
                    public int a;
                    public int b;
                }}

                public struct SimilarComp1 : IComponentData
                {{
                    {toTest}
                }}
                ";
                return testData;
            }

            string CompileAndGetFieldsHash(string versionToTest)
            {
                var tree = CSharpSyntaxTree.ParseText(versionToTest);
                var customTemplates = @"
            using Unity.Netcode;
            using System.Collections.Generic;
            namespace Unity.Netcode.Generators
            {
                internal static partial class UserDefinedTemplates
                {
                    static partial void RegisterTemplates(List<TypeRegistryEntry> templates)
                    {
                        templates.AddRange(new[]
                        {
                            new TypeRegistryEntry
                            {
                                Type = ""System.Single"",
                                Quantized = true,
                                Smoothing = SmoothingAction.Clamp
                                SupportCommand = false,
                                Composite = false,
                                SubType = 123,
                                Template = $""NetCode.GhostSnapshotValueFloat.cs""
                            },
                        });
                    }
                }
            }";

                var templateTree = CSharpSyntaxTree.ParseText(customTemplates);
                var results = GeneratorTestHelpers.RunGenerators(tree, templateTree);

                Assert.AreEqual(0, results.Diagnostics.Count(d=>d.Severity >= DiagnosticSeverity.Error));

                var outputTree = results.GeneratedSources[0].SyntaxTree;
                var initBlockWalker = new InializationBlockWalker();
                outputTree.GetCompilationUnitRoot().Accept(initBlockWalker);
                Assert.IsNotNull(initBlockWalker.Intializer);

                var hashField = initBlockWalker.Intializer?.Expressions
                    .First(e => ((AssignmentExpressionSyntax)e).Left.ToString() == "GhostFieldsHash");
                Assert.IsTrue(hashField.IsKind(SyntaxKind.SimpleAssignmentExpression));
                var hashFieldValue = ((AssignmentExpressionSyntax)hashField!).Right.ToString();
                Assert.AreNotEqual("0", hashFieldValue);

                return hashFieldValue;
            }

            List<string> differentHashes = new();

            // index 0
            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField]public int ValueA;
                [GhostField]public int ValueB;
            ")));

            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField]public int ValueB; // swapped
                [GhostField]public int ValueA;
            ")));

            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField]public float ValueA; // different type
                [GhostField]public int ValueB;
            ")));

            var hashNonReplicatedField = CompileAndGetFieldsHash(GetTestCode(@"
                public int ValueA; // non replicated
                [GhostField]public int ValueB;
            "));
            differentHashes.Add(hashNonReplicatedField);

            var sameHashNonReplicated = CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField(SendData = false)]public int ValueA; // different setting
                [GhostField]public int ValueB;
            "));
            Assert.AreEqual(hashNonReplicatedField, sameHashNonReplicated, "these two declarations should be virtually the same and should produce the same hash, as we have the same set of fields, types and replication configurations");

            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField(Quantization = 1)]public int ValueA; // different setting
                [GhostField]public int ValueB;
            ")));

            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField(Composite = true)]public Composite ValueA; // composite is different
                [GhostField]public int ValueB;
            ")));
            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField(Composite = false)]public Composite ValueA; // composite is different
                [GhostField]public int ValueB;
            ")));
            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField(Composite = true)]public Composite2 ValueA; // composite is different
                [GhostField]public int ValueB;
            ")));

            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField(Smoothing = SmoothingAction.Interpolate)]public float ValueA; // different setting. it's a float, but should be the same as the previous version with a float too
                [GhostField]public int ValueB;
            ")));

            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField(SubType = 123, Quantization=1)]public float ValueA; // different settings
                [GhostField]public int ValueB;
            ")));

            differentHashes.Add(CompileAndGetFieldsHash(GetTestCode(@"
                [GhostField(Quantization=1)]public float ValueA; // different settings
                [GhostField]public int ValueB;
            ")));



            for (int i = 0; i < differentHashes.Count; i++)
            {
                for (int j = 0; j < differentHashes.Count; j++)
                {
                    if (i == j) continue;
                    Assert.AreNotEqual(differentHashes[i], differentHashes[j], $"error hash {i} and {j} are equal!");
                }
            }
        }

        [Test]
        public void SourceGenerator_RPC_Struct()
        {
            var testData = @"
            using Unity.Netcode;
            namespace Unity.Test.RPCs
            {
                [CustomMessage]
                public partial struct TestRPC
                {
                }
            }
            ";

            RPCAttributeDeclarationTests(testData);
        }

        [Test]
        public void SourceGenerator_RPC_Struct_AttributeFullName()
        {
            var testData = @"
            using Unity.Netcode;
            namespace Unity.Test.RPCs
            {
                [CustomMessage]
                public partial struct TestRPC
                {
                }
            }
            ";

            RPCAttributeDeclarationTests(testData);
        }

        private void RPCAttributeDeclarationTests(string testData)
        {
            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.RPCs.Count, "RPC struct not identified.");
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(2, results.GeneratedSources.Length, "Num generated files does not match, we should generate two files one for the RPC and one for the CommandSerialiser (RPC).");

            var root = results.GeneratedSources[0].SyntaxTree.GetCompilationUnitRoot();

            // Check we are in a matching namespace
            Assert.AreEqual(1, root.Members.Count, "Generated code should only have one member. It should be a namespace.");
            Assert.AreEqual(SyntaxKind.NamespaceDeclaration, root.Members[0].Kind(), "First memeber is not a namespace.");
            var namespaceDeclaration = (NamespaceDeclarationSyntax)root.Members[0];

            Assert.AreEqual("Unity.Test.RPCs", namespaceDeclaration.Name.ToString(), "Generated namespace is incorrect. It should match the namespace of the RPC Struct");

            // check namespace only contrains one declaration
            Assert.AreEqual(1, namespaceDeclaration.Members.Count, "Generated namespace should only contain new partial struct.");

            // check the declaration is a struct
            Assert.AreEqual(SyntaxKind.StructDeclaration, namespaceDeclaration.Members[0].Kind(), "Generated member is not a struct.");

            var generatedStructDeclaration = (StructDeclarationSyntax)namespaceDeclaration.Members[0];

            // check its got the right name
            Assert.AreEqual("TestRPC", generatedStructDeclaration.Identifier.Text, "Generated RPC struct has the wrong name. It should match the provided struct name (since its a partial extension).");

            // check its partial
            var partialNode = from mod in generatedStructDeclaration.Modifiers where mod.IsKind(SyntaxKind.PartialKeyword) select mod;
            Assert.AreEqual(1, partialNode.Count(), "Generated type is not declared partial.");

            // Check it has the correct inheritance
            var baseType = generatedStructDeclaration.DescendantNodes().OfType<SimpleBaseTypeSyntax>()
                .FirstOrDefault(node => node.ToString().Contains("ICustomMessage"));
            Assert.IsNotNull(baseType);
        }

        [Test]
        public void SourceGenerator_RPC_HandleFunction()
        {
            var testData = @"
            using Unity.Netcode;
            namespace Unity.Test.RPCs
            {
                [CustomMessage]
                public partial struct TestRPC
                {
                    public int value;
                    public void Handle()
                    {
                    }
                }
            }
            ";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.RPCs.Count, "RPC struct not identified.");
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match, we should generate two files one for the RPC and one for the CommandSerialiser (RPC).");

            // We should probably test for more things here but its a very simple generator
        }

        [Test]
        public void SourceGenerator_RPC_Method()
        {
            var testData = @"
            using Unity.Netcode;
            namespace Unity.Test.RPCs
            {
                public class RPCMethod
                {
                    [RPC(SendDirection.ServerToClient)]
                    public static void TestServerToClient( int testValue )
                    { }
                    [RPC(sendDirection:SendDirection.ClientToServer)]
                    public static void TestClientToServer( int testValue )
                    { }
                }
            }
            ";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(2, walker.Receiver.RPCs.Count, "RPC struct not identified.");
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(5, results.GeneratedSources.Length, "Num generated files does not match the expected number.");
        }

        [Test]
        public void SourceGenerator_GhostBehaviour_InGlobalNamespace_GeneratesValidPartialClass()
        {
            var testData = @"
            using Unity.Netcode;

            public partial class GlobalNamespaceBehaviour : GhostBehaviour
            {
                GhostField<int> m_Health = new(10);
            }
            ";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            var results = GeneratorTestHelpers.RunGenerators(tree);

            var generatedPartial = results.GeneratedSources.FirstOrDefault(s => s.HintName.Contains("GlobalNamespaceBehaviour_generate"));
            Assert.IsNotNull(generatedPartial.SourceText, "The partial class for the GhostBehaviour was not generated.");
            var generatedText = generatedPartial.SourceText.ToString();
            Assert.IsFalse(generatedText.Contains("<global namespace>"), $"Generated code must not emit Roslyn's '<global namespace>' placeholder:\n{generatedText}");
            Assert.IsFalse(generatedText.Contains("namespace "), $"A GhostBehaviour in the global namespace must not be wrapped in a namespace declaration:\n{generatedText}");
            var syntaxErrors = CSharpSyntaxTree.ParseText(generatedText).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.AreEqual(0, syntaxErrors.Length, $"Generated code has syntax errors: {string.Join<Diagnostic>("\n", syntaxErrors)}\n{generatedText}");
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error), string.Join("\n", results.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        [Test]
        public void SourceGenerator_GhostBehaviour_InNamespace_GeneratesPartialClassInSameNamespace()
        {
            var testData = @"
            using Unity.Netcode;

            namespace My.Game.Namespace
            {
                public partial class NamespacedBehaviour : GhostBehaviour
                {
                    GhostField<int> m_Health = new(10);
                }
            }
            ";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            var results = GeneratorTestHelpers.RunGenerators(tree);

            var generatedPartial = results.GeneratedSources.FirstOrDefault(s => s.HintName.Contains("NamespacedBehaviour_generate"));
            Assert.IsNotNull(generatedPartial.SourceText, "The partial class for the GhostBehaviour was not generated.");
            var generatedText = generatedPartial.SourceText.ToString();
            Assert.IsTrue(generatedText.Contains("namespace My.Game.Namespace"), $"Generated partial class must live in the user's namespace:\n{generatedText}");
            var syntaxErrors = CSharpSyntaxTree.ParseText(generatedText).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.AreEqual(0, syntaxErrors.Length, $"Generated code has syntax errors: {string.Join<Diagnostic>("\n", syntaxErrors)}\n{generatedText}");
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error), string.Join("\n", results.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        [Test]
        public void SourceGenerator_GhostBehaviour_GhostInput_InitializesAndRegistersInputBuffer()
        {
            var testData = @"
            using Unity.Netcode;

            namespace My.Game
            {
                public struct MyInput : IInputComponentData
                {
                    public int Value;
                }
                public partial class InputBehaviour : GhostBehaviour
                {
                    GhostInput<MyInput> m_Input;
                }
            }
            ";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            var results = GeneratorTestHelpers.RunGenerators(tree);

            var generatedPartial = results.GeneratedSources.FirstOrDefault(s => s.HintName.Contains("InputBehaviour_generate"));
            Assert.IsNotNull(generatedPartial.SourceText, "The partial class for the GhostBehaviour was not generated.");
            var generatedText = generatedPartial.SourceText.ToString();
            Assert.That(generatedText, Does.Contain("InitializeGhostInput(ref m_Input, withInitialValue);"));
            Assert.That(generatedText, Does.Contain("TearDownGhostInput(ref m_Input);"));
            Assert.That(generatedText, Does.Contain("yield return ComponentType.ReadWrite<global::My.Game.MyInput>();"));
            Assert.That(generatedText, Does.Contain("yield return ComponentType.ReadWrite<InputBufferData<global::My.Game.MyInput>>();"));
            var syntaxErrors = CSharpSyntaxTree.ParseText(generatedText).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.AreEqual(0, syntaxErrors.Length, $"Generated code has syntax errors: {string.Join<Diagnostic>("\n", syntaxErrors)}\n{generatedText}");
            Assert.AreEqual(0, results.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error), string.Join("\n", results.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        [Test]
        public void SourceGenerator_GhostBehaviour_ErrorOnGeneratedComponent_ReportsOriginalMessage()
        {
            var testData = @"
            using Unity.Netcode;

            public partial class InvalidFieldBehaviour : GhostBehaviour
            {
                GhostField<string> m_Name = new(""name"");
            }

            public partial class ValidFieldBehaviour : GhostBehaviour
            {
                GhostField<int> m_Health = new(10);
            }
            ";

            LogAssert.Expect(LogType.Error, new Regex(".*InvalidFieldBehaviour_m_Name_Gen\\.m_Value.*Types must have either valid \\[GhostField\\] attributes, or a \\[GhostEnabledBit\\].*"));

            var tree = CSharpSyntaxTree.ParseText(testData);
            var preprocessorSymbols = new[] { "NETCODE_GAMEOBJECT_BRIDGE_EXPERIMENTAL" }; //todo: remove once the experimental define is removed
            var compilation = GeneratorTestHelpers.CreateCompilationWithPreProcessorSymbols(preprocessorSymbols, tree);
            var results = GeneratorTestHelpers.CreateGeneratorDriver().RunGenerators(compilation).GetRunResult().Results[0];

            var allDiagnostics = string.Join("\n", results.Diagnostics);
            Assert.IsNull(results.Exception, allDiagnostics);
            // Unity's compiler rejects diagnostics located in a syntax tree outside the compilation and replaces the message with that rejection
            Assert.IsTrue(results.Diagnostics.All(d => !d.Location.IsInSource || compilation.ContainsSyntaxTree(d.Location.SourceTree)), allDiagnostics);
            Assert.IsTrue(results.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage().Contains("InvalidFieldBehaviour_m_Name_Gen")), allDiagnostics);
            Assert.IsTrue(results.GeneratedSources.Any(s => s.HintName.Contains("ValidFieldBehaviour_m_Health_Gen")), "Code generation was aborted for the rest of the assembly.");
        }

        [Test]
        public void SourceGenerator_RPC_GhostRPCMethod()
        {
            var testData = @"
            using Unity.Netcode;

            public class RPCMethod : GhostBehaviour
            {
                [RPC(SendDirection.ServerToClient)]
                public void TestRPCMethod( int someValue )
                { }
            }
            ";

            var receiver = GeneratorTestHelpers.CreateSyntaxReceiver();
            var walker = new TestSyntaxWalker { Receiver = receiver };
            var tree = CSharpSyntaxTree.ParseText(testData);
            tree.GetCompilationUnitRoot().Accept(walker);
            Assert.AreEqual(1, walker.Receiver.RPCs.Count, "RPC struct not identified.");
            var results = GeneratorTestHelpers.RunGenerators(tree);
            Assert.AreEqual(3, results.GeneratedSources.Length, "Num generated files does not match, we should generate two files one for the RPC and one for the CommandSerialiser (RPC).");
        }

        const string k_MsBuildProjectPath = "ProjectPath.UnityAdditionalFile.txt";
        const string k_BeeProjectPath = "Unity.Netcode.UnityAdditionalFile.txt";

        const string k_MinimalGhostSource = @"
            using Unity.Entities;
            using Unity.Netcode;

            namespace ProjectPathTests
            {
                public struct SomeComponent : IComponentData
                {
                    [GhostField] public int Value;
                }
            }
            ";

        /// <summary>
        /// Run the generator with the global project path override removed, so the project path can only come from
        /// the additional files, and with <paramref name="extraFiles"/> appended after the package templates.
        /// </summary>
        static void RunGeneratorWithoutProjectPathOption(params AdditionalText[] extraFiles)
        {
            var toRun = CSharpSyntaxTree.ParseText(k_MinimalGhostSource);
            GeneratorTestHelpers.RunGeneratorsWithAllOptions(removedOptions: [GlobalOptions.ProjectPath], extraAdditionalFiles: extraFiles, syntaxTree: toRun);
        }

        public enum SystemToUse
        {
            MSBuild,
            Bee
        }

        [Test]
        public void ProjectPathIsResolvedWhenAnotherAdditionalFileComesFirst([Values] SystemToUse systemToUse)
        {
            var projectPath = GeneratorTestHelpers.CreateTempProjectDirectory();
            try
            {
                GeneratorTestHelpers.InMemoryAdditionalFile file;
                if (systemToUse == SystemToUse.MSBuild)
                {
                    var markerPath = Path.Combine(projectPath, "Library", "MSBuild", k_MsBuildProjectPath);
                    // MsBuild appends a newline to the file
                    file = new GeneratorTestHelpers.InMemoryAdditionalFile(markerPath, projectPath + Environment.NewLine);
                }
                else
                {
                    var markerPath = Path.Combine(projectPath, "Library", "Bee", k_BeeProjectPath);
                    file = new GeneratorTestHelpers.InMemoryAdditionalFile(markerPath, projectPath);
                }

                // WriteLinesToFile, which the MSBuild pipeline uses to produce this file, appends a trailing newline.
                RunGeneratorWithoutProjectPathOption(file);

                Assert.AreEqual(projectPath, Helpers.ProjectPath, "The project path must be resolved by file name, whatever its position in AdditionalFiles.");
                Assert.IsTrue(Helpers.CanWriteFiles, "Resolving the project path should leave file writing enabled.");
            }
            finally
            {
                Directory.Delete(projectPath, true);
            }
        }

        [Test]
        public void MissingProjectPathAdditionalFileDisablesDiskWritesInsteadOfThrowing()
        {
            Assert.DoesNotThrow(() => RunGeneratorWithoutProjectPathOption());
            Assert.IsFalse(Helpers.CanWriteFiles, "Without a project path the generator must not try to write files.");
            Assert.IsFalse(Helpers.WriteLogToDisk, "Without a project path the generator must not try to write logs.");
        }

        [Test]
        public void ProjectPathAdditionalFileHoldingSomethingOtherThanAPathIsIgnored()
        {
            var markerPath = Path.Combine("Library", "MSBuild", k_MsBuildProjectPath);

            var additionalFile = new GeneratorTestHelpers.InMemoryAdditionalFile(markerPath,"#templateid:Some.Template" + Environment.NewLine + "body");
            Assert.DoesNotThrow(() => RunGeneratorWithoutProjectPathOption(additionalFile));
            Assert.IsFalse(Helpers.CanWriteFiles, "A file that is not a project path must not be used as one.");
        }
    }
}
