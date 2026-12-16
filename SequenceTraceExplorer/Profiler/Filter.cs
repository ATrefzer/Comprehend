using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SequenceTraceExplorer.Profiler
{
    /// <summary>
    ///     1. No filters at all, default is everything is visible
    ///     2. Only include filters, default is everything is hidden
    ///     3. Only exclude filters, default is everything is visible
    ///     4. Both filters, default is everything is hidden, then include is applied,
    ///        then exclude to exclude again.
    /// </summary>
    public class Filter
    {
        private readonly List<Regex> _excludeRules = new List<Regex>();
        private readonly List<Regex> _includeRules = new List<Regex>();
        private readonly List<Regex> _entryRules = new List<Regex>();

        private Filter()
        {
        }

        public static Filter Default() => new Filter();

        public static Filter FromFile(string file)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
            {
                return new Filter();
            }

            var filter = new Filter();
            List<Regex> rules = null;

            foreach (var line in File.ReadAllLines(file))
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("//"))
                {
                    continue;
                }

                if (trimmed == "@exclude_function_patterns")
                {
                    rules = filter._excludeRules;
                    continue;
                }

                if (trimmed == "@include_function_patterns")
                {
                    rules = filter._includeRules;
                    continue;
                }

                if (trimmed == "@entry_functions")
                {
                    rules = filter._entryRules;
                    continue;
                }

                if (rules != null)
                {
                    rules.Add(new Regex(trimmed, RegexOptions.Compiled));
                }
            }

            return filter;
        }

        public List<Regex> GetEntryFunctions() => _entryRules.ToList();

        public bool IsFiltered(string function)
        {
            if (_includeRules.Count == 0 && _excludeRules.Count == 0)
            {
                return false;
            }

            var hidden = _includeRules.Count > 0 || _excludeRules.Count == 0;

            foreach (var rule in _includeRules)
            {
                if (rule.IsMatch(function))
                {
                    hidden = false;
                    break;
                }
            }

            foreach (var rule in _excludeRules)
            {
                if (rule.IsMatch(function))
                {
                    hidden = true;
                    break;
                }
            }

            return hidden;
        }
    }
}
