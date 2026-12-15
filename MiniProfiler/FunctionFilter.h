#pragma once

#include <regex>
#include <string>
#include <vector>

class FunctionFilter
{
public:
	bool LoadFromFile(const std::wstring& filePath);

	bool HasRules() const
	{
		return !_includeRules.empty() || !_excludeRules.empty();
	}

	// Fast check against "<moduleName>!" using substring exclude rules only.
	// If this returns true, every function in the module is guaranteed to be excluded,
	// so expensive metadata lookups can be skipped completely.
	bool IsModuleGuaranteedExcluded(const std::wstring& modulePrefix) const;

	// Full filter evaluation matching Launcher.Profiler.Filter semantics:
	// 1. No rules -> visible (not filtered)
	// 2. Include rules present -> hidden by default, shown if any include matches
	// 3. Exclude rules always override and hide matching functions
	bool IsFiltered(const std::wstring& fullName) const;

private:
	struct Rule
	{
		bool isLiteral = false;
		bool isPrefix = false;
		std::wstring literal;
		std::wregex regex;

		bool Matches(const std::wstring& text) const;
	};

	static Rule CompileRule(const std::wstring& pattern);
	static std::wstring Trim(const std::wstring& s);

	std::vector<Rule> _includeRules;
	std::vector<Rule> _excludeRules;
};
