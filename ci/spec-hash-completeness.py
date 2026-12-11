#!/usr/bin/env python3
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, '..'))

ROOT_TYPE = 'WorkloadDesiredSpec'

HASHER = 'src/Reeve.Workloads.Domain/DesiredSpec/SpecHasher.cs'

RECORD_ROOTS = ['src/Reeve.Workloads.Abstractions']


def _skip_literal(text, i):
    n = len(text)
    start = i
    while i < n and text[i] in '$@':
        i += 1
    if i >= n or text[i] not in '"\'':
        return None
    interpolated = '$' in text[start:i]
    verbatim = '@' in text[start:i]

    if text[i] == "'":
        return _skip_char_literal(text, i)

    fence = i
    while fence < n and text[fence] == '"':
        fence += 1
    quotes = fence - i

    if quotes >= 3:
        return _skip_raw_string(text, fence, quotes)
    if quotes == 2:
        return i + 2
    return _skip_string_body(text, i + 1, interpolated, verbatim)


def _skip_char_literal(text, i):
    n = len(text)
    i += 1
    while i < n and text[i] != "'":
        i += 2 if text[i] == '\\' else 1
    return min(i + 1, n)


def _skip_raw_string(text, fence, quotes):
    n = len(text)
    marker = '"' * quotes
    j = fence
    while j < n:
        k = text.find(marker, j)
        if k < 0:
            return n
        end = k
        while end < n and text[end] == '"':
            end += 1
        if end - k == quotes:
            return end
        j = end
    return n


def _skip_string_body(text, i, interpolated, verbatim):
    n = len(text)
    depth = 0
    while i < n:
        i, depth, closed = _string_step(text, i, depth, interpolated, verbatim)
        if closed:
            return i
    return n


def _string_step(text, i, depth, interpolated, verbatim):
    c = text[i]
    if interpolated and c == '{':
        if text[i + 1:i + 2] == '{':
            return i + 2, depth, False
        return i + 1, depth + 1, False
    if interpolated and depth > 0:
        i, depth = _skip_interpolation_char(text, i, depth)
        return i, depth, False
    if c == '\\' and not verbatim:
        return i + 2, depth, False
    if c == '"':
        if verbatim and text[i + 1:i + 2] == '"':
            return i + 2, depth, False
        return i + 1, depth, True
    return i + 1, depth, False


def _skip_interpolation_char(text, i, depth):
    if text[i] == '}':
        return i + 1, depth - 1
    nested = _skip_literal(text, i)
    if nested is not None and nested > i:
        return nested, depth
    return i + 1, depth


def _blank(out, start, stop):
    for k in range(start, min(stop, len(out))):
        if out[k] != '\n':
            out[k] = ' '


def blank_bodies(text):
    out = list(text)
    n = len(text)
    unterminated = []

    for match in re.finditer(r'^[ \t]*#[^\n]*', text, re.M):
        _blank(out, match.start(), match.end())
    text = ''.join(out)

    i = 0
    while i < n:
        i = _blank_step(text, out, i, unterminated)
    return ''.join(out), unterminated


def _blank_step(text, out, i, unterminated):
    if text.startswith('//', i):
        end = text.find('\n', i)
        end = len(text) if end < 0 else end
        _blank(out, i, end)
        return end
    if text.startswith('/*', i):
        return _blank_block_comment(text, out, i, unterminated)
    if text[i] in '"\'$@':
        return _blank_literal(text, out, i, unterminated)
    return i + 1


def _blank_block_comment(text, out, i, unterminated):
    end = text.find('*/', i)
    if end < 0:
        unterminated.append(text.count('\n', 0, i) + 1)
        _blank(out, i, len(text))
        return len(text)
    _blank(out, i, end + 2)
    return end + 2


def _blank_literal(text, out, i, unterminated):
    n = len(text)
    end = _skip_literal(text, i)
    if end is None:
        return i + 1
    if end >= n and not text[n - 1:n].endswith(('"', "'")):
        unterminated.append(text.count('\n', 0, i) + 1)
    _blank(out, i, end)
    return max(end, i + 1)


RECORD_DECL = re.compile(r'\brecord\s+(?P<name>[A-Z]\w*)\s*(?P<tail>[({;])')

PROP_ACCESSOR = re.compile(
    r'^[ \t]*public\s+(?:required\s+)?(?P<type>[^\s;=]\S*(?:[ \t]+\S+)*?)\s+(?P<name>[A-Za-z_]\w*)\s*\{\s*get\b', re.M)
PROP_EXPRESSION = re.compile(
    r'^[ \t]*public\s+(?:required\s+)?(?P<type>[^\s;=]\S*(?:[ \t]+\S+)*?)\s+(?P<name>[A-Za-z_]\w*)\s*=>', re.M)

COLLECTION = re.compile(r'^(?:IReadOnlyList|IReadOnlyCollection|IReadOnlySet|IList|ICollection|IEnumerable|List|HashSet)<(?P<of>.+)>$')
DICTIONARY = re.compile(r'^(?:IReadOnlyDictionary|IDictionary|Dictionary|SortedDictionary)<[^,]+,\s*(?P<of>\S.*)>$')


def path_without_whitespace(text):
    return re.sub(r'\s+', '', text).replace('?.', '.')


def unwrap(type_name):
    previous = None
    current = type_name.strip()
    while current != previous:
        previous = current
        current = current.rstrip('?').strip()
        for pattern in (COLLECTION, DICTIONARY):
            match = pattern.match(current)
            if match:
                current = match.group('of').strip()
                break
    return current


def brace_span(text, start):
    i = text.find('{', start)
    if i < 0:
        return None
    depth = 0
    while i < len(text):
        if text[i] == '{':
            depth += 1
        elif text[i] == '}':
            depth -= 1
            if depth == 0:
                return (text.find('{', start), i)
        i += 1
    return None


def parse_records(text):
    blanked, unterminated = blank_bodies(text)
    records = {}
    for match in RECORD_DECL.finditer(blanked):
        name = match.group('name')
        if match.group('tail') == '(':
            records[name] = {'props': {}, 'positional': True}
            continue
        if match.group('tail') == ';':
            continue
        span = brace_span(blanked, match.end() - 1)
        if span is None:
            continue
        body = blanked[span[0]:span[1]]
        inner = [m.start() for m in RECORD_DECL.finditer(body)]
        if inner:
            body = body[:inner[0]]
        props = {}
        for pattern in (PROP_ACCESSOR, PROP_EXPRESSION):
            for prop in pattern.finditer(body):
                props[prop.group('name')] = prop.group('type').strip()
        records[name] = {'props': props, 'positional': False}
    return records, unterminated


IS_PATTERN = re.compile(r'(?P<lhs>\S+)\s+is\s+(?:not\s+)?\{\s*\}\s*(?P<name>[A-Za-z_]\w*)')
FOREACH_PATTERN = re.compile(r'foreach\s*\(\s*var\s+(?P<name>[A-Za-z_]\w*)\s+in\s+(?P<lhs>\S+)')
TRAILING_PATH = re.compile(r'(?:^|[^\w.?])(?P<path>[A-Za-z_]\w*(?:\??\.[A-Za-z_]\w*)*)$')
LEADING_PATH = re.compile(r'^(?P<path>[A-Za-z_]\w*(?:\??\.[A-Za-z_]\w*)*)')

# `spec-hash-excluded: Type.Property -- reason`. Read from the RAW text: the blanker would erase it.
EXCLUSION = re.compile(
    r'//\s*spec-hash-excluded:\s*(?P<type>[A-Z]\w*)\.(?P<prop>[A-Za-z_]\w*)\s*(?:--|—)\s*(?P<reason>\S(?:.*\S)?)[ \t]*$',
    re.M)

MIN_REASON = 20


def parse_exclusions(text):
    exclusions, unreasoned = {}, []
    for match in EXCLUSION.finditer(text):
        line = text.count('\n', 0, match.start()) + 1
        reason = match.group('reason').strip()
        key = (match.group('type'), match.group('prop'))
        if len(reason) < MIN_REASON:
            unreasoned.append((line, f"{key[0]}.{key[1]}", reason))
            continue
        exclusions[key] = (reason, line)
    loose = len(re.findall(r'//\s*spec-hash-excluded:', text))
    return exclusions, unreasoned, loose


def walk(records, type_name, segments):
    current = type_name
    for segment in segments:
        record = records.get(current)
        if record is None or segment not in record['props']:
            return
        yield (current, segment)
        current = unwrap(record['props'][segment])


BINDING_PATTERNS = ((IS_PATTERN, False), (FOREACH_PATTERN, True))


def _resolve(records, bindings, reads, lhs, leading=False):
    found = (LEADING_PATH if leading else TRAILING_PATH).search(lhs.strip())
    if found is None:
        return None
    segments = [s.strip() for s in path_without_whitespace(found.group('path')).split('.')]
    head, rest = segments[0], segments[1:]
    current = bindings.get(head)
    if current is None:
        return None
    for owner, prop in walk(records, current, rest):
        reads.add((owner, prop))
        current = unwrap(records[owner]['props'][prop])
    return current


def _declared_bindings(records, blanked):
    bindings = {}
    for name in records:
        for match in re.finditer(rf'\b{name}\??\s+(?P<var>[a-z_]\w*)\s*[,)=;]', blanked):
            bindings.setdefault(match.group('var'), name)
    return bindings


def _infer_bindings(records, blanked, bindings, reads):
    for _ in range(2):
        for pattern, is_element in BINDING_PATTERNS:
            for match in pattern.finditer(blanked):
                resolved = _resolve(records, bindings, reads, match.group('lhs'), leading=is_element)
                if resolved is None:
                    continue
                bindings.setdefault(match.group('name'), unwrap(resolved) if is_element else resolved)


def _unresolved_bindings(records, text, blanked, bindings, reads):
    unresolved = []
    for pattern, is_element in BINDING_PATTERNS:
        for match in pattern.finditer(blanked):
            if _resolve(records, bindings, reads, match.group('lhs'), leading=is_element) is None:
                line = text.count('\n', 0, match.start()) + 1
                unresolved.append((line, match.group('lhs').strip()))
    return unresolved


def _direct_reads(records, blanked, bindings, reads):
    for name, type_name in bindings.items():
        for match in re.finditer(rf'\b{name}((?:\s*\??\.\s*[A-Za-z_]\w*)+)', blanked):
            segments = [s for s in path_without_whitespace(match.group(1)).split('.') if s]
            for owner, prop in walk(records, type_name, segments):
                reads.add((owner, prop))


def parse_hasher(text, records):
    blanked, unterminated = blank_bodies(text)
    reads, unresolved = set(), []
    bindings = _declared_bindings(records, blanked)

    if ROOT_TYPE not in records:
        unresolved.append((0, f"the root type {ROOT_TYPE} is not declared in the scanned tree"))

    _infer_bindings(records, blanked, bindings, reads)
    unresolved.extend(_unresolved_bindings(records, text, blanked, bindings, reads))
    _direct_reads(records, blanked, bindings, reads)

    for line in unterminated:
        unresolved.append((line, 'a literal or block comment that never closes'))
    return bindings, reads, unresolved


def _classify_properties(records, reads, exclusions, type_name, props, missing, hashed, queue):
    for prop, prop_type in sorted(props.items()):
        key = (type_name, prop)
        if key in reads:
            hashed.append(key)
            leaf = unwrap(prop_type)
            if leaf in records:
                queue.append(leaf)
        elif key not in exclusions:
            missing.append(key)


def _walk_graph(records, reads, exclusions):
    missing, hashed, unreadable, seen = [], [], [], set()
    queue = [ROOT_TYPE] if ROOT_TYPE in records else []
    while queue:
        type_name = queue.pop()
        if type_name in seen:
            continue
        seen.add(type_name)
        record = records[type_name]
        if record['positional']:
            unreadable.append(type_name)
            continue
        _classify_properties(records, reads, exclusions, type_name, record['props'], missing, hashed, queue)
    return missing, hashed, unreadable, seen


def _stale_reason(records, reads, seen, type_name, prop):
    record = records.get(type_name)
    if record is None:
        return 'no such type'
    if prop not in record['props']:
        return 'no such property'
    if (type_name, prop) in reads:
        return 'the hasher DOES write it'
    if type_name not in seen:
        return 'nothing hashed reaches this type'
    return None


def _stale_exclusions(records, reads, seen, exclusions):
    stale = []
    for (type_name, prop), (_reason, line) in sorted(exclusions.items()):
        why = _stale_reason(records, reads, seen, type_name, prop)
        if why is not None:
            stale.append((line, type_name, prop, why))
    return stale


def analyze(records, hasher_text):
    exclusions, unreasoned, loose = parse_exclusions(hasher_text)
    _bindings, reads, unresolved = parse_hasher(hasher_text, records)

    if loose != len(exclusions) + len(unreasoned):
        unresolved.append((0, f"{loose} spec-hash-excluded markers, {len(exclusions) + len(unreasoned)} parsed"))

    missing, hashed, unreadable, seen = _walk_graph(records, reads, exclusions)
    stale = _stale_exclusions(records, reads, seen, exclusions)

    return {
        'missing': sorted(missing), 'hashed': sorted(set(hashed)), 'exclusions': exclusions,
        'stale': stale, 'unresolved': unresolved, 'unreasoned': unreasoned,
        'unreadable': unreadable, 'types': sorted(seen),
    }


def _fixture(records, hasher):
    return analyze(parse_records(records)[0], hasher)


IMAGE_ONLY_SPEC = 'public sealed record WorkloadDesiredSpec\n{\n    public required string Image { get; init; }\n}\n'
IMAGE_ONLY_CANONICALIZE = 'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n    w.WriteString("image", spec.Image);\n}\n'

SELF_TEST_MISSING = {
    'a property nobody writes': (
        'public sealed record WorkloadDesiredSpec\n{\n    public required string Image { get; init; }\n'
        '    public string Forgotten { get; init; }\n}\n',
        IMAGE_ONLY_CANONICALIZE,
        {('WorkloadDesiredSpec', 'Forgotten')}),

    'a property only a DOC COMMENT mentions': (
        'public sealed record WorkloadDesiredSpec\n{\n    public required string Image { get; init; }\n'
        '    public string Forgotten { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    // Forgotten is deliberately not written here -- see spec.Forgotten.\n'
        '    w.WriteString("image", spec.Image);\n}\n',
        {('WorkloadDesiredSpec', 'Forgotten')}),

    'a property of a NESTED record': (
        'public sealed record WorkloadDesiredSpec\n{\n    public Nested? Inner { get; init; }\n}\n'
        'public sealed record Nested\n{\n    public required string A { get; init; }\n'
        '    public required string B { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    if (spec.Inner is { } n)\n    {\n        w.WriteString("a", n.A);\n    }\n}\n',
        {('Nested', 'B')}),

    'a name that COLLIDES with a hashed property on another type': (
        'public sealed record WorkloadDesiredSpec\n{\n    public One? First { get; init; }\n'
        '    public Two? Second { get; init; }\n}\n'
        'public sealed record One\n{\n    public required string MountPath { get; init; }\n}\n'
        'public sealed record Two\n{\n    public required string MountPath { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    if (spec.First is { } one)\n    {\n        w.WriteString("m", one.MountPath);\n    }\n'
        '    if (spec.Second is { } two)\n    {\n        w.WriteString("x", "y");\n    }\n}\n',
        {('Two', 'MountPath')}),

    'a property of a foreach ELEMENT': (
        'public sealed record WorkloadDesiredSpec\n{\n    public IReadOnlyList<Item> Items { get; init; } = [];\n}\n'
        'public sealed record Item\n{\n    public required string Id { get; init; }\n'
        '    public required string Size { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    foreach (var i in spec.Items.OrderBy(x => x.Id, StringComparer.Ordinal))\n'
        '    {\n        w.WriteString("id", i.Id);\n    }\n}\n',
        {('Item', 'Size')}),

    'a property of a DICTIONARY VALUE': (
        'public sealed record WorkloadDesiredSpec\n{\n    public IReadOnlyDictionary<string, Item> Map { get; init; }\n}\n'
        'public sealed record Item\n{\n    public required string Id { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n    w.WriteNumber("n", spec.Map.Count);\n}\n',
        {('Item', 'Id')}),

    'an EXPRESSION-BODIED property nobody writes': (
        'public sealed record WorkloadDesiredSpec\n{\n    public required string Image { get; init; }\n'
        '    public string Derived => Image + "!";\n}\n',
        IMAGE_ONLY_CANONICALIZE,
        {('WorkloadDesiredSpec', 'Derived')}),

    'a binding declared AFTER the one it depends on is read': (
        'public sealed record WorkloadDesiredSpec\n{\n    public Mid? Inner { get; init; }\n}\n'
        'public sealed record Mid\n{\n    public Deep? Deeper { get; init; }\n}\n'
        'public sealed record Deep\n{\n    public required string A { get; init; }\n'
        '    public required string B { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    if (n.Deeper is { } d)\n    {\n        w.WriteString("a", d.A);\n    }\n'
        '    if (spec.Inner is { } n)\n    {\n        w.WriteString("x", "y");\n    }\n}\n',
        {('Deep', 'B')}),

    'a record DECLARED INSIDE another record body': (
        'public sealed record WorkloadDesiredSpec\n{\n    public required string Image { get; init; }\n'
        '    public Holder? Held { get; init; }\n}\n'
        'public sealed record Holder\n{\n    public required string Own { get; init; }\n'
        '    public sealed record Buried\n    {\n        public required string NotMine { get; init; }\n    }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    w.WriteString("image", spec.Image);\n'
        '    if (spec.Held is { } h)\n    {\n        w.WriteString("o", "1");\n    }\n}\n',
        {('Holder', 'Own')}),

    'a property read only through a HELPER that re-binds the type': (
        'public sealed record WorkloadDesiredSpec\n{\n    public Nested? Inner { get; init; }\n}\n'
        'public sealed record Nested\n{\n    public required string A { get; init; }\n'
        '    public required string B { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    if (spec.Inner is { } n)\n    {\n        WriteNested(w, n);\n    }\n}\n'
        'private static void WriteNested(Utf8JsonWriter w, Nested nested)\n{\n'
        '    w.WriteString("a", nested.A);\n}\n',
        {('Nested', 'B')}),
}

SELF_TEST_CLEAN = {
    'a declared exclusion': (
        'public sealed record WorkloadDesiredSpec\n{\n    public required string Image { get; init; }\n'
        '    public string Nonce { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    // spec-hash-excluded: WorkloadDesiredSpec.Nonce -- a restart nonce must never poison drift.\n'
        '    w.WriteString("image", spec.Image);\n}\n'),

    'an EXCLUDED property whose type nothing else reaches': (
        'public sealed record WorkloadDesiredSpec\n{\n    public required string Image { get; init; }\n'
        '    public IReadOnlyList<Note> Notes { get; init; } = [];\n}\n'
        'public sealed record Note\n{\n    public required string Text { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    // spec-hash-excluded: WorkloadDesiredSpec.Notes -- carried informationally, never materialized.\n'
        '    w.WriteString("image", spec.Image);\n}\n'),

    'a chain that ends on a VALUE OBJECT outside the graph': (
        'public sealed record WorkloadDesiredSpec\n{\n    public required Health Health { get; init; }\n}\n'
        'public sealed record Health\n{\n    public required WorkloadHealthMode Mode { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    w.WriteString("mode", spec.Health.Mode.Value);\n}\n'),

    'an EXPRESSION-BODIED property that is written': (
        'public sealed record WorkloadDesiredSpec\n{\n    public string Image => "x";\n}\n',
        IMAGE_ONLY_CANONICALIZE),
}

SELF_TEST_STALE = {
    'no such property': (
        IMAGE_ONLY_SPEC,
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    // spec-hash-excluded: WorkloadDesiredSpec.Gone -- removed two majors ago, entry never was.\n'
        '    w.WriteString("image", spec.Image);\n}\n'),

    'excluded AND written -- a contradiction, not redundancy': (
        IMAGE_ONLY_SPEC,
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    // spec-hash-excluded: WorkloadDesiredSpec.Image -- says one thing while the code does another.\n'
        '    w.WriteString("image", spec.Image);\n}\n'),

    'a type no hashed path reaches': (
        IMAGE_ONLY_SPEC +
        'public sealed record Orphan\n{\n    public required string A { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    // spec-hash-excluded: Orphan.A -- an entry for a record the hash cannot see from anywhere.\n'
        '    w.WriteString("image", spec.Image);\n}\n'),
}

SELF_TEST_UNREADABLE = {
    'a POSITIONAL record the graph reaches': (
        'public sealed record WorkloadDesiredSpec\n{\n    public Positional? Inner { get; init; }\n}\n'
        'public sealed record Positional(string A, string B);\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    if (spec.Inner is { } p)\n    {\n        w.WriteString("a", p.A);\n    }\n}\n'),
}

SELF_TEST_UNRESOLVED = {
    'a binding whose expression is not a spec path': (
        IMAGE_ONLY_SPEC,
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    w.WriteString("image", spec.Image);\n'
        '    if (SomewhereElse.Compute() is { } other)\n    {\n        w.WriteString("o", "1");\n    }\n}\n'),
}

SELF_TEST_UNREASONED = {
    'a marker with no real reason': (
        'public sealed record WorkloadDesiredSpec\n{\n    public required string Image { get; init; }\n'
        '    public string Nonce { get; init; }\n}\n',
        'private static string Canonicalize(WorkloadDesiredSpec spec)\n{\n'
        '    // spec-hash-excluded: WorkloadDesiredSpec.Nonce -- nope\n'
        '    w.WriteString("image", spec.Image);\n}\n'),
}


def _missing_failures(label, case):
    records, hasher, wanted = case
    result = _fixture(records, hasher)
    failures = []
    if set(result['missing']) != wanted:
        failures.append(f"MISSING  {label}: got {sorted(result['missing'])}, wanted {sorted(wanted)}")
    if result['unresolved']:
        failures.append(f"UNRESOLVED {label}: {result['unresolved']}")
    return failures


def _clean_failures(label, case):
    records, hasher = case
    result = _fixture(records, hasher)
    noise = result['missing'] + result['stale'] + result['unresolved'] + result['unreasoned']
    return [f"FLAGGED  {label}: {noise}"] if noise else []


def _expects(key, title):
    def failures(label, case):
        records, hasher = case
        return [] if _fixture(records, hasher)[key] else [f"{title}  {label}"]
    return failures


SELF_TEST_GROUPS = (
    (SELF_TEST_MISSING, _missing_failures),
    (SELF_TEST_CLEAN, _clean_failures),
    (SELF_TEST_STALE, _expects('stale', 'NOT STALE')),
    (SELF_TEST_UNREADABLE, _expects('unreadable', 'NOT UNREADABLE')),
    (SELF_TEST_UNRESOLVED, _expects('unresolved', 'NOT UNRESOLVED')),
    (SELF_TEST_UNREASONED, _expects('unreasoned', 'NOT UNREASONED')),
)


def self_test():
    failures = []
    for cases, check in SELF_TEST_GROUPS:
        for label, case in cases.items():
            failures.extend(check(label, case))

    for failure in failures:
        print(f"  {failure}")
    total = sum(len(cases) for cases, _check in SELF_TEST_GROUPS)
    print(f"SELF-TEST {total - len(failures)}/{total}")
    return 1 if failures else 0


def cs_files(root):
    for base, _dirs, names in os.walk(os.path.join(ROOT, root)):
        if f'{os.sep}obj{os.sep}' in base + os.sep or f'{os.sep}bin{os.sep}' in base + os.sep:
            continue
        for name in sorted(names):
            if name.endswith('.cs'):
                yield os.path.join(base, name)


def _load_records():
    records, duplicates, unreadable_sources = {}, [], []
    for tree in RECORD_ROOTS:
        for path in cs_files(tree):
            with open(path, encoding='utf-8', errors='replace') as handle:
                parsed, unterminated = parse_records(handle.read())
                for line in unterminated:
                    unreadable_sources.append((os.path.relpath(path, ROOT), line))
                for name, record in parsed.items():
                    if name in records and records[name] != record:
                        duplicates.append(name)
                    records[name] = record
    return records, duplicates, unreadable_sources


def _print_summary(result, records):
    print(f"HASHED={len(result['hashed'])}  EXCLUDED={len(result['exclusions'])}  MISSING={len(result['missing'])}"
          f"  TYPES={len(result['types'])}  DECLARED RECORDS={len(records)}")
    print()
    for type_name in result['types']:
        hashed = [p for t, p in result['hashed'] if t == type_name]
        excluded = [p for t, p in result['exclusions'] if t == type_name]
        print(f"  {type_name:<28} hashed {len(hashed):>2}   excluded {len(excluded):>2}")


def _print_unresolved(unresolved):
    print()
    for line, subject in unresolved:
        print(f"  NOTE: {HASHER}:{line}: could not resolve `{subject}`.")
    print("  Not a failure: an unwalked binding loses READS, so it can only over-report. It is printed")
    print("  because a MISSING line below may be its shadow rather than a real hole.")


def _print_missing(missing):
    print()
    for type_name, prop in missing:
        print(f"  {type_name}.{prop}")
    print()
    print("FAIL: each property above is reachable from the desired spec, is NOT written into the")
    print("canonical form, and is NOT declared excluded. Either canonicalize it, or add")
    print("`// spec-hash-excluded: Type.Property -- why` beside the code that decided not to.")
    print("Until then the engine cannot see drift on it, and nothing else will say so.")


def _print_source_problems(result, unreadable_sources):
    problems = False
    for path, line in unreadable_sources:
        print(f"\n  FAIL: {path}:{line}: a literal or block comment never closes.")
        print("  Over-blanking a record source deletes property declarations, and a property never seen is")
        print("  one this scan cannot report missing. This is the one direction it can fail quietly.")
        problems = True

    if result['unresolved']:
        _print_unresolved(result['unresolved'])

    for name in result['unreadable']:
        print(f"\n  FAIL: {name} is a POSITIONAL record; its properties are in a parameter list this scan")
        print("  does not read, so it would be graded as having none.")
        problems = True
    return problems


def _print_exclusion_problems(result):
    problems = False
    for line, subject, reason in result['unreasoned']:
        print(f"\n  FAIL: {HASHER}:{line}: the exclusion for {subject} gives no reason ({reason!r}).")
        print(f"  An exclusion is a decision; write down why, in at least {MIN_REASON} characters.")
        problems = True

    for line, type_name, prop, why in result['stale']:
        print(f"\n  FAIL: {HASHER}:{line}: the exclusion for {type_name}.{prop} is stale -- {why}.")
        problems = True

    if result['missing']:
        _print_missing(result['missing'])
        problems = True
    return problems


def main():
    check = '--check' in sys.argv[1:]
    if '--self-test' in sys.argv[1:]:
        return self_test()

    records, duplicates, unreadable_sources = _load_records()

    hasher_path = os.path.join(ROOT, HASHER)
    with open(hasher_path, encoding='utf-8', errors='replace') as handle:
        hasher_text = handle.read()

    if f'Compute({ROOT_TYPE} ' not in hasher_text:
        print(f"FAIL: {HASHER} has no `Compute({ROOT_TYPE} ...)` -- ROOT_TYPE is stale.")
        return 1

    result = analyze(records, hasher_text)
    _print_summary(result, records)

    if duplicates:
        print()
        for name in sorted(set(duplicates)):
            print(f"  FAIL: two different records are both called {name}; the graph cannot be walked by name.")
        return 1

    problems = _print_source_problems(result, unreadable_sources)
    problems = _print_exclusion_problems(result) or problems

    return 1 if (check and problems) else 0


if __name__ == '__main__':
    sys.exit(main())
