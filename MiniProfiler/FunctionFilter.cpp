#include "pch.h"
#include "FunctionFilter.h"
#include <fstream>
#include <sstream>

std::wstring FunctionFilter::Trim(const std::wstring& s)
{
	const auto first = s.find_first_not_of(L" \t\r\n");
	if (first == std::wstring::npos)
	{
		return L"";
	}
	const auto last = s.find_last_not_of(L" \t\r\n");
	return s.substr(first, last - first + 1);
}

bool FunctionFilter::Rule::Matches(const std::wstring& text) const
{
	if (isLiteral)
	{
		if (isPrefix)
		{
			return text.size() >= literal.size() &&
				text.compare(0, literal.size(), literal) == 0;
		}
		return text.find(literal) != std::wstring::npos;
	}

	return std::regex_search(text, regex);
}

FunctionFilter::Rule FunctionFilter::CompileRule(const std::wstring& pattern)
{
	Rule rule;

	// Optimize common regex patterns from filters.txt (e.g. "System\..*", "get_", "^Foo\..*")
	// into plain literal substring/prefix checks so FunctionIDMapper2 runs in nanoseconds.
	std::wstring work = pattern;
	bool hasStartAnchor = false;

	if (!work.empty() && work.front() == L'^')
	{
		hasStartAnchor = true;
		work.erase(0, 1);
	}

	// Strip trailing ".*" which is a no-op for regex_search
	while (work.size() >= 2 && work[work.size() - 2] == L'.' && work[work.size() - 1] == L'*')
	{
		// Make sure the '.' itself was not escaped (e.g. "\.*")
		size_t backslashCount = 0;
		for (size_t i = work.size() - 2; i > 0 && work[i - 1] == L'\\'; --i)
		{
			++backslashCount;
		}
		if ((backslashCount % 2) == 1)
		{
			break;
		}
		work.erase(work.size() - 2, 2);
	}

	// Try to interpret `work` as a pure literal string (allowing escaped punctuation like \.)
	std::wstring unescaped;
	unescaped.reserve(work.size());
	bool canBeLiteral = true;

	for (size_t i = 0; i < work.size(); ++i)
	{
		const wchar_t c = work[i];
		if (c == L'\\')
		{
			if (i + 1 < work.size())
			{
				const wchar_t next = work[i + 1];
				// Standard regex character classes (\d, \w, \s, \b, etc.) require regex engine
				if (next == L'.' || next == L'_' || next == L'-' || next == L'!' ||
					next == L'+' || next == L'<' || next == L'>' || next == L'`' ||
					next == L'$' || next == L'[' || next == L']' || next == L'(' ||
					next == L')' || next == L'\\' || next == L'/')
				{
					unescaped.push_back(next);
					++i;
					continue;
				}
			}
			canBeLiteral = false;
			break;
		}

		if (c == L'.' || c == L'^' || c == L'$' || c == L'*' || c == L'+' ||
			c == L'?' || c == L'[' || c == L']' || c == L'(' || c == L')' ||
			c == L'{' || c == L'}' || c == L'|')
		{
			canBeLiteral = false;
			break;
		}

		unescaped.push_back(c);
	}

	if (canBeLiteral && !unescaped.empty())
	{
		rule.isLiteral = true;
		rule.isPrefix = hasStartAnchor;
		rule.literal = std::move(unescaped);
		return rule;
	}

	rule.isLiteral = false;
	rule.regex = std::wregex(pattern, std::regex_constants::ECMAScript | std::regex_constants::optimize);
	return rule;
}

bool FunctionFilter::LoadFromFile(const std::wstring& filePath)
{
	_includeRules.clear();
	_excludeRules.clear();

	if (filePath.empty())
	{
		return false;
	}

	// Read file bytes and convert UTF-8 (with optional BOM) to wstring
	std::ifstream file(filePath, std::ios::binary);
	if (!file.is_open())
	{
		return false;
	}

	std::string raw((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
	if (raw.empty())
	{
		return true;
	}

	// Strip UTF-8 BOM if present
	size_t offset = 0;
	if (raw.size() >= 3 &&
		static_cast<unsigned char>(raw[0]) == 0xEF &&
		static_cast<unsigned char>(raw[1]) == 0xBB &&
		static_cast<unsigned char>(raw[2]) == 0xBF)
	{
		offset = 3;
	}

	std::wstring content;
	const int needed = ::MultiByteToWideChar(
		CP_UTF8, 0, raw.data() + offset, static_cast<int>(raw.size() - offset), nullptr, 0);
	if (needed > 0)
	{
		content.resize(needed);
		::MultiByteToWideChar(
			CP_UTF8, 0, raw.data() + offset, static_cast<int>(raw.size() - offset), &content[0], needed);
	}

	std::wistringstream stream(content);
	std::wstring line;
	std::vector<Rule>* activeRules = nullptr;

	while (std::getline(stream, line))
	{
		const auto trimmed = Trim(line);
		if (trimmed.empty() || (trimmed.size() >= 2 && trimmed[0] == L'/' && trimmed[1] == L'/'))
		{
			continue;
		}

		if (trimmed == L"@exclude_function_patterns")
		{
			activeRules = &_excludeRules;
			continue;
		}
		if (trimmed == L"@include_function_patterns")
		{
			activeRules = &_includeRules;
			continue;
		}
		if (trimmed == L"@entry_functions")
		{
			// Entry functions are only used by the UI, not for filtering
			activeRules = nullptr;
			continue;
		}

		if (activeRules != nullptr)
		{
			try
			{
				activeRules->push_back(CompileRule(trimmed));
			}
			catch (const std::regex_error&)
			{
				// Ignore malformed regex lines instead of crashing target app
			}
		}
	}

	return true;
}

bool FunctionFilter::IsModuleGuaranteedExcluded(const std::wstring& modulePrefix) const
{
	// An exclude rule always overrides include rules.
	// If a literal exclude rule matches "<moduleName>!", it is guaranteed to match
	// every "<moduleName>!<typeName>.<funcName>" in that module.
	for (const auto& rule : _excludeRules)
	{
		if (rule.isLiteral && rule.Matches(modulePrefix))
		{
			return true;
		}
	}
	return false;
}

bool FunctionFilter::IsFiltered(const std::wstring& fullName) const
{
	if (_includeRules.empty() && _excludeRules.empty())
	{
		return false;
	}

	// Same semantics as Launcher.Profiler.Filter.IsFiltered:
	// If include rules exist, default is hidden; otherwise default is visible.
	bool hidden = !_includeRules.empty();

	for (const auto& rule : _includeRules)
	{
		if (rule.Matches(fullName))
		{
			hidden = false;
			break;
		}
	}

	for (const auto& rule : _excludeRules)
	{
		if (rule.Matches(fullName))
		{
			hidden = true;
			break;
		}
	}

	return hidden;
}
