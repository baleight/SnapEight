"""Genera src/lang.blood dai testi in assets/*.json e src/symbols.blood dai tracciati delle icone.

Uso: python tools/gen.py <percorso di Symbols.cs>   (il secondo file solo se il percorso è dato)
"""
import json, re, sys, pathlib
root = pathlib.Path(__file__).resolve().parent.parent

def lit(s):
    s = s.replace('SnapEight', 'SnapBlood')
    return '"' + s.replace('\\', '\\\\').replace('"', '\\"').replace('\n', '\\n').replace('\r', '').replace('\t', '\\t').replace('$', '$$') + '"'

out = ['/// Testi dell\'interfaccia. File generato da tools/gen.py: si modificano assets/it.json ed en.json.', 'namespace snap', '']
for lang in ('it', 'en'):
    data = json.loads((root / f'assets/{lang}.json').read_text('utf-8-sig'))
    out.append(f'pub fn text_{lang}(key: str) -> str {{')
    out.append('    match key {')
    out += [f'        "{k}" => {lit(v)},' for k, v in data.items()]
    out += ['        _ => "",', '    }', '}']
(root / 'src/lang.blood').write_text('\n'.join(out) + '\n', 'utf-8', newline='\n')

if len(sys.argv) > 1:
    src = pathlib.Path(sys.argv[1]).read_text('utf-8-sig')
    out = ['/// Tracciati delle icone: Material Symbols di Google, Outlined, peso 400 (licenza Apache 2.0). Generato da tools/gen.py.', 'namespace snap', '']
    names = []
    for name, body in re.findall(r'public const string (\w+) =\s*((?:"[^"]*"\s*\+?\s*)+);', src):
        data = ''.join(re.findall(r'"([^"]*)"', body))
        const = 'SYM_' + re.sub(r'(?<!^)([A-Z])', r'_\1', name).upper()
        names.append(const)
        out.append(f'pub const {const}: str = "{data}"')
    out += ['', 'pub fn all_symbols() -> Vec<str> { [' + ', '.join(names) + '] }']
    (root / 'src/symbols.blood').write_text('\n'.join(out) + '\n', 'utf-8', newline='\n')
    print(len(names), 'icone')
