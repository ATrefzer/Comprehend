using SequenceTraceExplorer.Diagrams;
using SequenceTraceExplorer.Profiler;

namespace SequenceTraceExplorer.Models
{
    public abstract class FunctionCall : IFunctionPresentation
    {
        protected readonly FunctionInfo Info;

        protected FunctionCall(FunctionInfo info)
        {
            Info = info;
        }

        public bool IsRecursive { get; internal set; }
        public bool TailCall { get; internal set; }
        public bool IsBanned => Info.IsBanned;
        public ulong Id => Info.Id;
        public string FullName => Info.FullName;
        public bool HasVisibleChildren { get; set; }
        public bool IsPublic => Info.IsPublic;
        public bool IsCtor => Info.IsCtor;
        public string TypeName => Info.TypeName;
        public string Function => Info.Function;

        public override bool Equals(object obj) => obj is FunctionCall other && Info.Id == other.Info.Id;

        public override int GetHashCode() => Info.Id.GetHashCode();
    }
}
