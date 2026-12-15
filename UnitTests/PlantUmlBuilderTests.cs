using GraphFormats.PlantUml;
using Launcher.Profiler;

namespace UnitTests
{
    [TestClass]
    public class PlantUmlBuilderTests
    {
        private sealed class FakeFunc : IFunctionPresentation
        {
            public FakeFunc(string typeName, string function)
            {
                TypeName = typeName;
                Function = function;
            }

            public string TypeName { get; }
            public string Function { get; }
        }

        [TestMethod]
        public void SplitName_ModuleAvailable()
        {
            var parts = new FunctionInfo(0, "module!namespace.class.function", true, false);
            Assert.AreEqual("function", parts.Function);
            Assert.AreEqual("module", parts.Module);
            Assert.AreEqual("namespace.class", parts.TypeName);
        }

        [TestMethod]
        public void SplitName_ModuleNotAvailable()
        {
            var parts = new FunctionInfo(0, "namespace.class.function", true, false);
            Assert.AreEqual("function", parts.Function);
            Assert.AreEqual("unknown", parts.Module);
            Assert.AreEqual("namespace.class", parts.TypeName);
        }

        [TestMethod]
        public void SplitName_GlobalModuleFunction_EmptyTypeName()
        {
            var parts = new FunctionInfo(0, "CSharpCodeAnalyst.dll!._initterm_m", true, false);
            Assert.AreEqual("_initterm_m", parts.Function);
            Assert.AreEqual("CSharpCodeAnalyst.dll", parts.Module);
            Assert.AreEqual("", parts.TypeName);
        }

        [TestMethod]
        public void PlantUmlBuilder_SanitizesCppCliTypesAndEmptyTypeNames()
        {
            var builder = new PlantUmlBuilder("CSharpCodeAnalyst", simplify: false);
            var actor = new FakeFunc("Actor", "Caller");
            var langSupport = new FakeFunc("<CrtImplementationDetails>.LanguageSupport", "InitializeVtables");
            var gcroot = new FakeFunc("gcroot<System::String ^>", "=");
            var globalFunc = new FakeFunc("", "_initterm_m");

            builder.AddEdge(actor, langSupport);
            builder.Activate(langSupport);
            builder.AddEdge(langSupport, gcroot);
            builder.Activate(gcroot);
            builder.Deactivate(gcroot);
            builder.AddEdge(langSupport, globalFunc);
            builder.Activate(globalFunc);
            builder.Deactivate(globalFunc);
            builder.Deactivate(langSupport);

            var uml = builder.Build();

            Assert.IsFalse(uml.Contains("::"), "PlantUML must not contain '::' in participant names.");
            Assert.IsFalse(uml.Contains("^"), "PlantUML must not contain '^' in participant names.");
            Assert.IsFalse(uml.Contains("->  :"), "PlantUML must not contain empty participant names.");
            Assert.IsFalse(uml.Contains("activate \r") || uml.Contains("activate \n"), "PlantUML must not contain empty activate.");
            Assert.IsTrue(uml.Contains("Actor -> _CrtImplementationDetails_.LanguageSupport : InitializeVtables"));
            Assert.IsTrue(uml.Contains("gcroot_System_String : ="));
            Assert.IsTrue(uml.Contains("-> Global : _initterm_m"));
            Assert.IsTrue(uml.Contains("activate Global"));
        }

        [TestMethod]
        public void PlantUmlBuilder_SanitizeIdentifier_HandlesKeywordsDigitsAndCollisions()
        {
            Assert.AreEqual("_end", PlantUmlBuilder.SanitizeIdentifier("end"));
            Assert.AreEqual("_123Type", PlantUmlBuilder.SanitizeIdentifier("123Type"));
            Assert.AreEqual("Global", PlantUmlBuilder.SanitizeIdentifier("   "));
            Assert.AreEqual("Global", PlantUmlBuilder.SanitizeIdentifier("::^<>"));
            Assert.AreEqual("Ns.Generic_1", PlantUmlBuilder.SanitizeIdentifier("Ns.Generic`1"));

            // Collision between two distinct raw types that sanitize to the same identifier
            var builder = new PlantUmlBuilder("Test", simplify: false);
            var a = new FakeFunc("Foo<A>", "M1");
            var b = new FakeFunc("Foo:A", "M2");
            builder.AddEdge(a, b);
            var uml = builder.Build();
            Assert.IsTrue(uml.Contains("Foo_A -> Foo_A_2 : M2"));
        }
    }
}
