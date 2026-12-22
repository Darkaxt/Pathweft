"""Apply the exact, hash-bound source edits a pinned Craft core needs; print their record.

Each edit names the pinned file's hash, so a new pin stops here until the edit is
reviewed again. With --check nothing is written, and a missing edit is an error: a
finished build cannot be recorded with an edit it was not built with. Only what no
public setting of the donor can do belongs here.
"""
import argparse
import hashlib
import json
from pathlib import Path

PATCHES={'photocraft':[dict(
    path='crates/text/src/fonts.rs',
    sha256='873daf7d679ce200718181108d65b0b5955bdb74b175868c976166ee3c6a4c1e',
    reason='The first text of a process waits for the installed-font scan. Leave the Windows font service out of it, which opens every installed face a second time; the font folders and the registry still name the installed fonts',
    edits=[('''            Arc::clone(Catalog::global())
''','''            Arc::clone(installed_catalog())
'''),('''pub fn installed_catalog() -> &'static Arc<Catalog> {
    Catalog::global()
}
''','''pub fn installed_catalog() -> &'static Arc<Catalog> {
    static INSTALLED: std::sync::OnceLock<Arc<Catalog>> = std::sync::OnceLock::new();
    INSTALLED.get_or_init(|| Arc::new(Catalog::new(FontEnv::from_process()).with_font_service(false).with_registry(true)))
}
''')])]}

parser=argparse.ArgumentParser()
parser.add_argument('--engine',required=True)
parser.add_argument('--source',required=True,type=Path)
parser.add_argument('--check',action='store_true',help='Require the edits to be in place already')
args=parser.parse_args()
records=[]
for patch in PATCHES.get(args.engine,[]):
    path=args.source/patch['path']
    current=path.read_bytes()
    original=current
    for old,new in patch['edits']:original=original.replace(new.encode(),old.encode())
    if hashlib.sha256(original).hexdigest()!=patch['sha256']:raise ValueError('The pinned source differs from the reviewed one: '+patch['path'])
    after=original
    for old,new in patch['edits']:
        if after.count(old.encode())!=1:raise ValueError('Expected one place to edit in '+patch['path'])
        after=after.replace(old.encode(),new.encode())
    if current!=after:
        if args.check:raise ValueError('The source was not patched before this build: '+patch['path'])
        path.write_bytes(after)
    records.append(dict(path=patch['path'],originalSha256=patch['sha256'],sha256=hashlib.sha256(after).hexdigest(),reason=patch['reason']))
print(json.dumps(records))
