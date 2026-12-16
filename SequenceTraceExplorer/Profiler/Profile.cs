using System.IO;

namespace SequenceTraceExplorer.Profiler
{
    public sealed class Profile
    {
        public Profile(string directory, string baseFile)
        {
            Directory = directory;
            BaseFile = baseFile;
        }

        public string Directory { get; }
        public string BaseFile { get; }
        public string IndexFile => Path.Combine(Directory, BaseFile + ".index");
        public string EventFile => Path.Combine(Directory, BaseFile + ".profile");

        public override string ToString() => BaseFile;

        public string GetName() => BaseFile.Replace(".", "_");
    }
}
