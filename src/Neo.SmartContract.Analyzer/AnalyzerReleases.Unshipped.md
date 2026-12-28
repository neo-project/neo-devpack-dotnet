### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|---------------------------------
NC4065  | Usage    | Info     | StringConcatenationInLoopAnalyzer
NC4066  | Syntax   | Error    | CollectionWithElementUsageAnalyzer
NC4067  | Syntax   | Error    | UnionDeclarationUsageAnalyzer

### Changed Rules

Rule ID | New Category | New Severity | Old Category | Old Severity | Notes
--------|--------------|--------------|--------------|--------------|------
NC4027  | Usage        | Error        | Usage        | Warning      | Typed catch clauses change behavior because Neo contracts catch System.Exception only.

### Removed Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|--------------------------------------
NC4049  | Syntax   | Error    | Global using directives are supported
NC4051  | Syntax   | Error    | UTF-8 string literals are supported
NC4053  | Syntax   | Error    | File-local types are supported
NC4054  | Syntax   | Error    | 'ref readonly' and 'in' parameters are supported
NC4061  | Syntax   | Error    | Extended property patterns are supported
NC4062  | Syntax   | Error    | Collection expression spread elements are supported
