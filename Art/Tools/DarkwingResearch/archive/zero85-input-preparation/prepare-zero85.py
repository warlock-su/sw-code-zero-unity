from pathlib import Path
import json, hashlib, shutil, subprocess

primary = Path(r'D:\Art\SW Code Zero Unity')
dest = Path(r'D:\Art\SW Code Zero Unity Builds\Unity-C-Reference-Qoder')
reference = Path(r'D:\Art\SW Code Zero Unity Builds\USA-C-Recomp-Kimi')
backup = Path(r'D:\Art\SW Code Zero Unity - Git Backups')
tracked = set(subprocess.check_output(['git', 'ls-files'], cwd=dest, text=True).splitlines())
manifest = []

def sha(p):
    h = hashlib.sha256()
    with p.open('rb') as f:
        for block in iter(lambda: f.read(1024 * 1024), b''):
            h.update(block)
    return h.hexdigest()

def copy(src, out, expected=None):
    assert out.resolve().is_relative_to(dest.resolve())
    digest = sha(src)
    if expected is not None:
        assert digest == expected, (str(src), digest, expected)
    existed = out.exists()
    relative = out.relative_to(dest).as_posix()
    normalized = False
    if existed and sha(out) != digest:
        # A new Git worktree may serialize tracked UTF-8 text with CRLF.
        assert relative in tracked, ('REFUSE OVERWRITE', str(out))
        a, b = src.read_bytes(), out.read_bytes()
        a.decode('utf-8'); b.decode('utf-8')
        assert a.replace(b'\r\n', b'\n') == b.replace(b'\r\n', b'\n'), ('CHANGED SOURCE', str(out))
        normalized = True
    elif not existed:
        out.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, out)
        assert sha(out) == digest
    manifest.append({'source': str(src), 'path': relative, 'bytes': out.stat().st_size,
                     'sha256': sha(out), 'sourceSha256': digest, 'copied': not existed,
                     'trackedLineEndingsOnly': normalized})

for src in (primary / 'Art/Unity/CodeZero').rglob('*'):
    if src.is_file() and not any(a in ('Library', 'bin', 'obj', '__pycache__', 'node_modules') for a in src.parts):
        copy(src, dest / src.relative_to(primary))
copy(primary / 'Art/Darkwing Duck (USA).nes', dest / 'Art/Darkwing Duck (USA).nes')
for name in ('20261031T021326Z', '20261019T050329Z', '20261022T164819Z', '20261019T212535Z', '20261024T183247Z'):
    for src in (primary / 'Art/Playthroughs' / name).iterdir():
        if src.is_file():
            copy(src, dest / src.relative_to(primary))
for src in [reference / 'Art/Temp/ZERO-72/darkwing-duck.exe', reference / 'Art/Temp/ZERO-72/recomp-8a601a6.zip']:
    copy(src, dest / 'Art/Temp/C-Reference' / src.name)
for src in (reference / 'Art/Temp/ZERO-72-route/new-human').iterdir():
    if src.is_file():
        copy(src, dest / 'Art/Temp/C-Reference/new-human' / src.name)
copy(reference / 'Art/Temp/ZERO-72-route/route-results.json', dest / 'Art/Temp/C-Reference/route-results.json')
catalog = json.loads((backup / '_retention-20261101/catalog.json').read_text(encoding='utf-8-sig'))
files = catalog['snapshots']['20261031-ZERO-72-kimi-ntsc']['files']
source_prefix = 'files/Art/Temp/ZERO-72/darkwing-duck-recomp/'
generated_prefix = 'files/Art/Temp/ZERO-72/build/generated/'
restored = 0
for name, meta in files.items():
    name = name.replace('\\', '/')
    if name.startswith(source_prefix):
        relative = 'source/' + name[len(source_prefix):]
    elif name.startswith(generated_prefix):
        relative = 'generated/' + name[len(generated_prefix):]
    else:
        continue
    covered = catalog['covered'][meta['sha256']]
    copy(backup / covered['path'], dest / 'Art/Temp/C-Reference' / relative, meta['sha256'])
    restored += 1
input_path = dest / 'Art/Playthroughs/20261031T021326Z/input.bin'
assert input_path.stat().st_size == 77688
assert sha(input_path) == 'ee97b1e9a30d3746b85d1cb573edb913ec6fe0e81f21e9a4148d82d6c08c73f6'
out = dest / 'Art/Temp/ZERO-85/prepared-inputs.json'
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps({'branch': 'codex/zero85-qoder-three-missions',
                          'baseMain': '5555b63ded9d2e1d93a9f49017aa5f36104ef7e6',
                          'files': manifest}, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
print(json.dumps({'verifiedFiles': len(manifest), 'copiedFiles': sum(x['copied'] for x in manifest),
                  'copiedBytes': sum(x['bytes'] for x in manifest if x['copied']),
                  'restoredCSourceFiles': restored, 'manifest': str(out)}, ensure_ascii=False))
