"""Import unmodified renderer app icons from the exact qualified source/runtime pins."""
import hashlib
import json
from pathlib import Path
import struct
import zipfile
import pefile
import argparse
import sys

sys.path.insert(0,str(Path(__file__).resolve().parent))
from libreoffice_pin import ROOT,RUNTIME

vendor=ROOT/'vendor/Office/icons';vendor.mkdir(exist_ok=True)
manifest=json.loads((ROOT/'vendor/Office/runtime-manifest.json').read_text())
parser=argparse.ArgumentParser()
parser.add_argument('--engine',action='append')
args=parser.parse_args()
record_path=vendor/'source-manifest.json'
records=json.loads(record_path.read_text()) if args.engine and record_path.exists() else []
for app in manifest['apps']:
    if args.engine and app['id'] not in args.engine:continue
    archive=Path('D:/BuildCache/Pathweft/office/sources')/app['sourceArchive']
    if hashlib.sha256(archive.read_bytes()).hexdigest()!=app['sourceSha256']:raise ValueError('Craft source pin differs')
    member='assets/app-icon/'+app['id']+'.ico'
    with zipfile.ZipFile(archive) as source:
        matches=[name for name in source.namelist() if name.split('/',1)[-1]==member]
        if len(matches)!=1:raise ValueError('Expected one app icon')
        content=source.read(matches[0])
        license_member=next((name for name in source.namelist() if name.split('/',1)[-1]=='assets/app-icon/LICENSE.txt'),None)
        if license_member:
            (ROOT/'vendor/Office/licenses'/app['id']/'app-icon-LICENSE.txt').write_bytes(source.read(license_member))
    (vendor/(app['id']+'.ico')).write_bytes(content)
    records=[record for record in records if record['id']!=app['id']]
    records.append(dict(id=app['id'],source=app['sourceUrl'],member=member,sha256=hashlib.sha256(content).hexdigest(),license='MIT OR Apache-2.0; see the pinned ATTRIBUTION.md app-icon entries'))

if args.engine:
    record_path.write_text(json.dumps(records,indent=2)+'\n',encoding='utf-8',newline='\n')
    print(json.dumps(records))
    raise SystemExit(0)

runtime=RUNTIME/'program/soffice.exe'
fallback=json.loads((ROOT/'vendor/Office/libreoffice-runtime-manifest.json').read_text())
expected=next(f for f in fallback['files'] if f['path']=='program/soffice.exe')['sha256']
if hashlib.sha256(runtime.read_bytes()).hexdigest()!=expected:raise ValueError('LibreOffice icon input differs')
with pefile.PE(str(runtime)) as pe:
    types={entry.id:entry for entry in pe.DIRECTORY_ENTRY_RESOURCE.entries}
    group=sorted(types[14].directory.entries,key=lambda e:e.id or 0)[0]
    entry=group.directory.entries[0].data.struct
    data=pe.get_data(entry.OffsetToData,entry.Size)
    reserved,kind,count=struct.unpack_from('<HHH',data)
    if reserved!=0 or kind!=1 or count<1:raise ValueError('Invalid app icon group')
    chunks=[];directory=bytearray(struct.pack('<HHH',0,1,count));offset=6+count*16
    icons={item.id:item for item in types[3].directory.entries}
    for index in range(count):
        width,height,colors,res,bits,depth,size,identity=struct.unpack_from('<BBBBHHIH',data,6+index*14)
        resource=icons[identity].directory.entries[0].data.struct
        chunk=pe.get_data(resource.OffsetToData,resource.Size)
        if len(chunk)!=size:raise ValueError('App icon resource length differs')
        directory.extend(struct.pack('<BBBBHHII',width,height,colors,res,bits,depth,size,offset));chunks.append(chunk);offset+=size
    content=bytes(directory)+b''.join(chunks)
(vendor/'libreoffice.ico').write_bytes(content)
records.append(dict(id='libreoffice',source=fallback['msiUrl'],member='program/soffice.exe RT_GROUP_ICON '+str(group.id),runtimeSha256=expected,sha256=hashlib.sha256(content).hexdigest(),license='Unmodified LibreOffice identification icon; see bundled LibreOffice LICENSE.html and NOTICE'))
(vendor/'source-manifest.json').write_text(json.dumps(records,indent=2)+'\n',encoding='utf-8',newline='\n')
print(json.dumps(records))
