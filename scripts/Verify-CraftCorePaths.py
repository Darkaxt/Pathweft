"""Reject a built core that names a build-machine folder it could open.

A donor may compile in where its build left data (VectorCraft's font folder), and
such a core works only on the machine that built it. Rust's own source locations
(.rs files, for panic messages) are the one kind of build path a core may hold.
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
name=rb'[\w .+()@-]+'
source=re.compile(rb'(?:'+separator+name+rb')*?'+separator+rb'[\w.+-]+?\.rs',re.ASCII)
found={};refused=[]
for root in roots:
    for match in re.finditer(root,data,re.IGNORECASE):
        rest=source.match(data,match.end())
        if rest:
            text=data[match.start():rest.end()].decode('ascii','replace');found[text]=found.get(text,0)+1
        else:refused.append(data[match.start():match.end()+160].decode('latin-1'))
if refused:raise SystemExit('The library names build folders:\n'+'\n'.join(ascii(text) for text in sorted(set(refused))[:20]))
print(json.dumps(dict(library=args.library.name,sourceLocations=len(found),otherBuildPaths=0)))
