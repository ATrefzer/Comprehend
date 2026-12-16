using System.Globalization;
using System.Xml.Linq;
using SequenceTraceExplorer.Diagrams;
using SequenceTraceExplorer.Models;
using SequenceTraceExplorer.Profiler;

namespace UnitTests
{
    [TestClass]
    public class SvgSequenceBuilderTests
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
        public void SvgSequenceBuilder_GeneratesValidXmlWithLeafActivationsCtorSelfCallAndGenerics()
        {
            var builder = new SvgSequenceBuilder("CSharpCodeAnalyst <v2>", simplify: true);
            var actor = new FakeFunc("Actor", "Caller");
            var app = new FakeFunc("MyApp.Core.App", "Run");
            var selfCall = new FakeFunc("MyApp.Core.App", "Validate<int & string>");
            var repoCtor = new FakeFunc("MyApp.Data.OrderRepository", "ctor");
            var repoSave = new FakeFunc("MyApp.Data.OrderRepository", "Save");

            builder.AddEdge(actor, app);
            builder.Activate(app);
            builder.AddEdge(app, selfCall);
            builder.Activate(selfCall);
            builder.Deactivate(selfCall);
            builder.NewObject(repoCtor);
            builder.AddEdge(app, repoCtor);
            builder.AddEdge(app, repoSave, "indirect");
            builder.Activate(repoSave);
            builder.Deactivate(repoSave);
            builder.Deactivate(app);

            string svg = builder.Build();
            var doc = XDocument.Parse(svg);
            XNamespace ns = "http://www.w3.org/2000/svg";

            var activations = doc.Descendants(ns + "rect")
                .Where(r => (string?)r.Attribute("class") == "activation")
                .ToList();
            Assert.AreEqual(3, activations.Count, "Expected outer App bar + nested self-call leaf bar + Repo.Save leaf bar.");

            var createdGroup = doc.Descendants(ns + "g").Single(g => (string?)g.Attribute("class") == "seq-created");
            Assert.AreEqual(1, createdGroup.Descendants(ns + "rect").Count());

            Assert.IsTrue(doc.Descendants(ns + "line").Any(l => (string?)l.Attribute("class") == "msg-line-indirect"));
            Assert.IsTrue(doc.Descendants(ns + "path").Any(p => (string?)p.Attribute("class") == "msg-line"));
            Assert.IsTrue(svg.Contains("Validate&lt;int &amp; string&gt;"));
        }

        [TestMethod]
        public void SvgSequenceBuilder_HandlesDuplicateCtorsAndStaticCallBeforeCtor()
        {
            var fApp = new SequenceTraceExplorer.Profiler.FunctionInfo(1, "App.dll!MyApp.App.Start", true, false);
            var fCtor = new SequenceTraceExplorer.Profiler.FunctionInfo(2, "App.dll!MyApp.Helper..ctor", true, false);
            var fWork = new SequenceTraceExplorer.Profiler.FunctionInfo(3, "App.dll!MyApp.Helper.Work", true, false);
            var fStatic = new SequenceTraceExplorer.Profiler.FunctionInfo(4, "App.dll!MyApp.Early.StaticCall", true, false);
            var fEarlyCtor = new SequenceTraceExplorer.Profiler.FunctionInfo(5, "App.dll!MyApp.Early..ctor", true, false);

            var root = new SequenceTraceExplorer.Models.TreeCall(fApp);
            var ctor1 = new SequenceTraceExplorer.Models.TreeCall(fCtor);
            ctor1.AddChild(new SequenceTraceExplorer.Models.TreeCall(fWork));
            root.AddChild(ctor1);
            root.AddChild(new SequenceTraceExplorer.Models.TreeCall(fCtor));
            root.AddChild(new SequenceTraceExplorer.Models.TreeCall(fStatic));
            root.AddChild(new SequenceTraceExplorer.Models.TreeCall(fEarlyCtor));

            var exporter = new SequenceTraceExplorer.Models.SequenceDiagramExport("Test", simplify: true);
            string svg = exporter.BuildText(root);
            var doc = XDocument.Parse(svg);
            XNamespace ns = "http://www.w3.org/2000/svg";

            // Helper is dynamically created once; Early was referenced before ctor so it is in top headers, not seq-created
            var createdGroup = doc.Descendants(ns + "g").Single(g => (string?)g.Attribute("class") == "seq-created");
            Assert.AreEqual(1, createdGroup.Descendants(ns + "rect").Count());

            var headersGroup = doc.Descendants(ns + "g").Single(g => (string?)g.Attribute("class") == "seq-headers");
            Assert.IsTrue(headersGroup.Value.Contains("Early"));
            Assert.IsFalse(headersGroup.Value.Contains("Helper"));
        }

        [TestMethod]
        public void SvgSequenceBuilder_TallDiagramExtendsLifelinesPast2000Px()
        {
            var builder = new SvgSequenceBuilder("TallTrace", simplify: true);
            var actor = new FakeFunc("Actor", "Caller");
            var worker = new FakeFunc("MyApp.Worker", "Tick");

            for (int i = 0; i < 120; i++)
            {
                builder.AddEdge(actor, worker);
                builder.Activate(worker);
                builder.Deactivate(worker);
            }

            string svg = builder.Build();
            var doc = XDocument.Parse(svg);
            XNamespace ns = "http://www.w3.org/2000/svg";

            double svgHeight = double.Parse(doc.Root!.Attribute("height")!.Value, CultureInfo.InvariantCulture);
            Assert.IsTrue(svgHeight > 4000, $"Expected tall diagram > 4000px, got {svgHeight}px.");

            var lifelines = doc.Descendants(ns + "line")
                .Where(l => (string?)l.Attribute("class") == "lifeline")
                .ToList();
            Assert.AreEqual(2, lifelines.Count);

            foreach (var line in lifelines)
            {
                double y2 = double.Parse(line.Attribute("y2")!.Value, CultureInfo.InvariantCulture);
                Assert.IsTrue(y2 > 3900, $"Lifeline must reach bottom of tall diagram, but stopped at y2={y2}.");
            }
        }

        [TestMethod]
        public void MermaidSequenceBuilder_GeneratesValidMarkdownReadyMermaid()
        {
            var fApp = new FunctionInfo(1, "App.dll!MyApp.App.Start", true, false);
            var fCtor = new FunctionInfo(2, "App.dll!MyApp.Helper..ctor", true, false);
            var fWork = new FunctionInfo(3, "App.dll!MyApp.Helper.Work", true, false);
            var fHidden = new FunctionInfo(4, "Sys.dll!Sys.Bridge.Run", true, isBanned: true);
            var fCallback = new FunctionInfo(5, "App.dll!MyApp.Target.OnDone", true, false);

            var root = new TreeCall(fApp);
            var ctor = new TreeCall(fCtor);
            ctor.AddChild(new TreeCall(fWork));
            root.AddChild(ctor);
            var hidden = new TreeCall(fHidden) { IsIncluded = false };
            hidden.AddChild(new TreeCall(fCallback));
            root.AddChild(hidden);

            string mmd = SequenceDiagramExport.BuildMermaid(root, title: null, simplify: true);

            Assert.IsTrue(mmd.StartsWith("sequenceDiagram"));
            Assert.IsTrue(mmd.Contains("actor P0 as Actor"));
            Assert.IsTrue(mmd.Contains("participant P1 as App"));
            Assert.IsTrue(mmd.Contains("create participant P2 as Helper"));
            Assert.IsTrue(mmd.Contains("P1->>P2: ctor"));
            Assert.IsTrue(mmd.Contains("P1-->>P3: OnDone"), "Indirect call should use dashed arrow.");
            Assert.IsFalse(mmd.Contains("deactivate P2"), "Ctor participant must not emit unmatched deactivate.");
        }
    }
}
