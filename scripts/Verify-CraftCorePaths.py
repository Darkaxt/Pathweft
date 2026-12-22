"""Reject a built core that names a build-machine folder it could open.

A donor may compile in where its build left data (VectorCraft's font folder), and
such a core works only on the machine that built it. Rust's own source locations
(.rs files, for panic messages) are the one kind of build path a core may hold.
Rust strings have no terminator, so the bytes after a folder can run on into some
other .rs name: a location counts only when it is a source file on this machine.
Run this where the core was built, before its sources are removed.
"""
import argparse
import json
from pathlib import Path
import re

parser=argparse.ArgumentParser()
parser.add_argument('--library',required=True,type=Path)
parser.add_argument('--root',required=True,action='append',help='A build folder: scratch, dependency cache')
args=parser.parse_args()
data=args.library.read_bytes()
separator=rb'(?:\\\\|\\|/)'
for root in args.root:
    if any(re.search(re.escape(form.encode('utf-16-le')),data,re.IGNORECASE) for form in (root.replace('\\','/'),root.replace('/','\\'))):
        raise SystemExit('The library names a build folder in UTF-16: '+root)
roots=[separator.join(re.escape(part.encode()) for part in re.split(r'[\\/]+',root.rstrip('\\/'))) for root in args.root]
following=re.compile(rb'(?:'+separator+rb'[\w .+()@-]+)+',re.ASCII)
found=set();refused=[]

def location(start,end):
    """The source file named at `start`, whose build folder ends at `end`, if there is one."""
    rest=following.match(data,end)
    if not rest:return None
    for stop in re.finditer(rb'\.rs',data[start:rest.end()]):
        text=data[start:start+stop.end()].decode('ascii','replace').replace('\\\\','\\')
        if text in found or Path(text).is_file():return text
    return None

for root in roots:
    for match in re.finditer(root,data,re.IGNORECASE):
        text=location(match.start(),match.end())
        if text:found.add(text)
        else:refused.append(data[match.start():match.end()+160].decode('latin-1'))
if refused:raise SystemExit('The library names build folders:\n'+'\n'.join(ascii(text) for text in sorted(set(refused))[:20]))
print(json.dumps(dict(library=args.library.name,sourceLocations=len(found),otherBuildPaths=0)))
