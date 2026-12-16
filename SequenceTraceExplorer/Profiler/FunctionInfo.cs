namespace SequenceTraceExplorer.Profiler
{
    public class FunctionInfo
    {
        public FunctionInfo(ulong id, string fullName, bool isPublic, bool isBanned)
        {
            Id = id;
            FullName = fullName;
            IsPublic = isPublic;
            IsBanned = isBanned;

            var bang = fullName.IndexOf('!');
            var lastDot = fullName.LastIndexOf('.');

            if (bang >= 0)
            {
                Module = fullName.Substring(0, bang).Trim('.');
                if (lastDot > bang)
                {
                    TypeName = fullName.Substring(bang + 1, lastDot - bang - 1).Trim('.');
                    Function = fullName.Substring(lastDot + 1).Trim('.');
                }
                else
                {
                    TypeName = string.Empty;
                    Function = fullName.Substring(bang + 1).Trim('.');
                }
            }
            else if (lastDot >= 0)
            {
                Module = "unknown";
                TypeName = fullName.Substring(0, lastDot).Trim('.');
                Function = fullName.Substring(lastDot + 1).Trim('.');
            }
            else
            {
                Module = "unknown";
                TypeName = string.Empty;
                Function = fullName.Trim('.');
            }
        }

        public string Function { get; }
        public string Module { get; }
        public string TypeName { get; }
        public ulong Id { get; }
        public string FullName { get; }
        public bool IsBanned { get; }
        public bool IsPublic { get; }
        public bool IsCtor => Function == ".ctor" || Function == "ctor";

        public override string ToString() => FullName;
    }
}
