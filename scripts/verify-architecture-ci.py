#!/usr/bin/env python3
"""Check Unity assembly boundaries and asset identities without launching Unity."""

from graphlib import CycleError, TopologicalSorter
import json
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / 'UnityProject/Assets/Project'
SCRIPTS = ROOT / 'scripts'
PERSONAL_PATH = re.compile(rb'c:[\\/]+users[\\/]+', re.I)
GUID = re.compile(r'^guid: ([0-9a-fA-F]{32})[ \t]*$', re.M)
FRIEND = re.compile(r'\bInternalsVisibleTo(?:Attribute)?\s*\(\s*([^)]*)\)')
# Preserve string literals while stripping comments, including URLs in strings.
COMMENTS = re.compile(r'(@"(?:[^"]|"")*"|"(?:\\.|[^"\\\n])*")|//[^\n]*|/\*[\s\S]*?\*/')
# Geometry.Core declares the two BuildingStyleMode enum values used by its consumers.
REGIONAL = r'\bProject\.Configuration\b|\bI?Hanoi(?!Hybrid\b|ProceduralOnly\b)\w*'
FORBIDDEN = {
    'Project.RoadNetwork': r'\bProject\.(Map|Import)\b',
    'Project.Map': r'\bProject\.(RoadNetwork|Import)\b',
    'Project.Geometry.Core': r'\b(OSM2Unity|Poly2Tri|BrainFramework)\b',
    'Project.Geometry.Unity': r'\b(OSM2Unity|BrainFramework|BuildingVariant)\b|\b(GameObject|transform)\??\.Find\b',
    'Project.Traffic': r'\b(BrainFramework|Project\.(TrafficAI|Visualization|Bootstrap)|UnityEngine\.UI)\b',
    'Project.TrafficAI': r'\b(InstanceColors|Project\.(Visualization|Bootstrap|Geometry)|UnityEngine\.UI)\b',
    'Project.Visualization': r'\b(BrainFramework|Project\.(TrafficAI|Bootstrap|Geometry))\b',
    'Project.WorldStreaming': r'\b(OSM2Unity|Poly2Tri|BrainFramework|Project\.(Configuration|TrafficAI|Visualization|Bootstrap)|UnityEngine\.UI)\b',
}


def runtime(name):
    return not name.endswith('.Editor') and not name.startswith('Project.Tests.')


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def check_assemblies(files, policy, errors):
    owners, graph = {}, {}
    for path in files:
        if path.suffix != '.asmdef':
            continue
        data = read_json(path)
        name = data['name']
        if name in graph or path.parent in owners:
            errors.append(f'{path.relative_to(ROOT)}: duplicate assembly name or directory')
        owners[path.parent] = name
        refs = set(data.get('references', []))
        graph[name] = refs
        if name not in policy:
            errors.append(f'{path.relative_to(ROOT)}: unexpected or obsolete assembly {name}')
            continue
        for ref in sorted(refs.difference(policy[name]['references'])):
            errors.append(f'{name}: forbidden reference to {ref}')
        platforms = data.get('includePlatforms', [])
        if runtime(name) and ('Editor' in platforms or 'UnityEditor' in json.dumps(data)
                              or any(ref.endswith('.Editor') for ref in refs)):
            errors.append(f'{name}: Editor dependency in runtime asmdef')
        if name.endswith('.Editor') and platforms != ['Editor']:
            errors.append(f'{name}: restrict includePlatforms to Editor')

    for name in sorted(policy.keys() - graph.keys()):
        errors.append(f'Missing assembly: {name}')
    try:
        tuple(TopologicalSorter(graph).static_order())
    except CycleError as exc:
        errors.append('Assembly cycle: ' + ' -> '.join(exc.args[1]))
    return owners


def check_source(path, owners, policy, errors):
    name = next((owners[d] for d in path.parents if d in owners), None)
    relative = path.relative_to(ROOT)
    if name not in policy:
        errors.append(f'{relative}: no allowed assembly owns this source')
        return
    source = path.read_text(encoding='utf-8-sig')
    code = COMMENTS.sub(lambda m: m.group(1) or ' ', source)
    for arg in FRIEND.findall(code):
        friend = re.fullmatch(r'@?"([^"]+)"', arg.strip())
        if name == 'Project.Import.Osm' or not friend or friend[1] not in policy[name]['friends']:
            errors.append(f'{relative}: {name} cannot grant InternalsVisibleTo({arg})')
    if not runtime(name):
        return
    patterns = [r'\bUnityEditor\b']
    if name not in {'Project.Configuration', 'Project.Bootstrap'}:
        patterns.append(REGIONAL)
    if name in FORBIDDEN:
        patterns.append(FORBIDDEN[name])
    code = re.sub(r'\s*\.\s*', '.', code)
    for pattern in patterns:
        match = re.search(pattern, code)
        if match:
            errors.append(f'{relative}: {name} cannot use {match[0]}')


def check_assets(files, scripts, errors):
    paths, guids = {}, {}
    for path in files:
        if path.suffix == '.cs' and path.with_suffix('.cs.meta') not in files:
            errors.append(f'{path.relative_to(ROOT)}: missing .cs.meta')
        if path.suffix != '.meta':
            continue
        asset = path.with_suffix('')
        if asset.suffix == '.cs' and asset not in files:
            errors.append(f'{path.relative_to(ROOT)}: orphan .cs.meta')
        match = GUID.search(path.read_text(encoding='utf-8-sig'))
        if not match:
            errors.append(f'{path.relative_to(ROOT)}: missing or malformed GUID')
            continue
        guid = match[1].lower()
        if guid in paths:
            errors.append(f'{path.relative_to(ROOT)}: duplicate GUID {guid} from {paths[guid]}')
        paths[guid] = path.relative_to(ROOT)
        guids[asset] = guid
    for script in scripts:
        asset = PROJECT / script['path']
        if guids.get(asset) != script['guid']:
            errors.append(f"{script['path']}: expected GUID {script['guid']}, found {guids.get(asset)}")
    return len(paths)


def check_personal_paths(files, errors):
    for path in files:
        with path.open('rb') as stream:
            chunk = stream.read(65536)
            if b'\0' in chunk[:8192]:  # Skip binary textures, models and other non-text assets.
                continue
            while chunk:
                if PERSONAL_PATH.search(chunk):
                    errors.append(f'{path.relative_to(ROOT)}: use a project-relative path')
                    break
                more = stream.read(65536)
                if not more:
                    break
                chunk = chunk[-16:] + more


def check_gitignore_and_assets(errors):
    gitignore = ROOT / '.gitignore'
    if not gitignore.is_file():
        errors.append('.gitignore: missing repository ignore file')
    else:
        lines = [line.strip() for line in gitignore.read_text(encoding='utf-8-sig').splitlines()]
        if '[Ll]ibrary/' in lines or 'Library/' in lines or 'library/' in lines:
            errors.append('.gitignore: unanchored Library/ rule hides UnityProject/Assets/Project/Hanoi/Library/')
        if '/UnityProject/[Ll]ibrary/' not in lines:
            errors.append('.gitignore: anchor Unity cache ignore to /UnityProject/[Ll]ibrary/')

    hanoi_lib = PROJECT / 'Hanoi/Library'
    manifest = hanoi_lib / 'library.json'
    if not manifest.is_file():
        errors.append('UnityProject/Assets/Project/Hanoi/Library/library.json: missing tracked asset manifest')
    models = list((hanoi_lib / 'Models').glob('*.fbx')) if (hanoi_lib / 'Models').is_dir() else []
    prefabs = list((hanoi_lib / 'Prefabs').glob('*.prefab')) if (hanoi_lib / 'Prefabs').is_dir() else []
    if len(models) < 83:
        errors.append(f'UnityProject/Assets/Project/Hanoi/Library/Models: expected >= 83 .fbx models, found {len(models)}')
    if len(prefabs) < 83:
        errors.append(f'UnityProject/Assets/Project/Hanoi/Library/Prefabs: expected >= 83 .prefab assets, found {len(prefabs)}')
    for prefab in prefabs:
        if not prefab.with_suffix('.prefab.meta').is_file():
            errors.append(f'{prefab.relative_to(ROOT)}: missing .prefab.meta')
    return len(models), len(prefabs)


def main():
    contract = read_json(SCRIPTS / 'architecture-policy.json')
    policy = {m['name']: m for m in contract['modules']}
    errors = []
    tests = {name for name in policy if name.startswith('Project.Tests.')}
    if len(policy) != 16 or tests != {'Project.Tests.EditMode', 'Project.Tests.PlayMode'}:
        errors.append('Expected 14 production modules plus EditMode and PlayMode')
    files = {p for p in PROJECT.rglob('*') if p.is_file()}
    owners = check_assemblies(files, policy, errors)
    sources = [p for p in files if p.suffix == '.cs']
    for path in sources:
        check_source(path, owners, policy, errors)
    guid_count = check_assets(files, contract['scripts'], errors)
    check_personal_paths(files.union(p for p in SCRIPTS.rglob('*') if p.is_file()), errors)
    model_count, prefab_count = check_gitignore_and_assets(errors)
    if errors:
        for error in sorted(errors):
            print(f'ERROR: {error}', file=sys.stderr)
        print(f'Architecture guard failed: {len(errors)} violation(s)', file=sys.stderr)
        return 1
    print('PASS: 14 production + 2 test assemblies, acyclic references, runtime isolation and friend grants')
    print(f"PASS: {len(sources)} script/meta pairs, {guid_count} unique GUIDs, "
          f"{len(contract['scripts'])} pinned scripts, {model_count} Hanoi models, {prefab_count} prefabs; "
          "anchored .gitignore; no personal paths in Assets/Project or scripts")
    return 0


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError, TypeError) as error:
        sys.exit(f'Architecture guard failed: {error}')
