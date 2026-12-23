"""Move the pinned Craft sources to each application's newest stable release.

Downloads the exact tagged source archive into the build cache, records its
commit and SHA-256 in vendor/Craft/source-candidates.json and leaves every
other manifest alone: a new pin is adopted only by building and staging it.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import urllib.request

ROOT=Path(__file__).resolve().parents[1]
parser=argparse.ArgumentParser()
parser.add_argument('--engine',action='append',help='Only this core; every core when omitted')
parser.add_argument('--archives-root',type=Path,default=Path('D:/BuildCache/Pathweft/office/sources'))
args=parser.parse_args()
path=ROOT/'vendor/Craft/source-candidates.json'
manifest=json.loads(path.read_text(encoding='utf-8'))

def api(route):
    return json.loads(subprocess.run(['gh','api',route],capture_output=True,check=True).stdout)

for app in manifest['apps']:
    name=app['id']
    if args.engine and name not in args.engine:continue
    release=api(f'repos/storytold/{name}/releases/latest')
    version=release['tag_name'].removeprefix('v')
    if release['draft'] or release['prerelease'] or not re.fullmatch(r'\d+\.\d+\.\d+',version):raise ValueError('Not a stable release: '+release['tag_name'])
    commit=api(f'repos/storytold/{name}/commits/{release["tag_name"]}')['sha']
    if commit==app['sourceCommit']:
        print(json.dumps(dict(app=name,version=version,unchanged=True)),flush=True);continue
    url=f'https://codeload.github.com/storytold/{name}/zip/{commit}'
    archive=args.archives_root/f'{name}-{commit}.zip'
    if not archive.exists():
        partial=archive.with_suffix('.partial')
        with urllib.request.urlopen(url) as response,partial.open('wb') as output:
            while block:=response.read(1<<20):output.write(block)
        partial.rename(archive)
    with archive.open('rb') as stream:digest=hashlib.file_digest(stream,'sha256').hexdigest()
    previous=app['version']
    app.clear()
    app.update(id=name,version=version,sourceCommit=commit,sourceArchive=archive.name,sourceUrl=url,sourceSha256=digest)
    print(json.dumps(dict(app=name,previous=previous,version=version,sourceCommit=commit,bytes=archive.stat().st_size)),flush=True)
manifest['status']='qualification-pending'
manifest['scope']='Selected source pins; adopted into vendor/Office/runtime-manifest.json only by a completed build'
path.write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf-8',newline='\n')
