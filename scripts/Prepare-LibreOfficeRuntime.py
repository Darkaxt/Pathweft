"""Fetch the pinned official MSI and source archives as data, without installing or launching Office.

Run it after setting vendor/Office/libreoffice-source.json; every file must match the hash there.
"""
import hashlib
import json
import shutil
import sys
import urllib.request
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parent))
from libreoffice_pin import CACHE,EVIDENCE,PIN

records=[]
for folder,item in [('archives',PIN['msi'])]+[('sources',x) for x in PIN['sources']]:
    target=CACHE/folder/item['name']
    target.parent.mkdir(parents=True,exist_ok=True)
    if not target.exists():
        part=target.with_name(target.name+'.part')
        with urllib.request.urlopen(item['url']) as response,part.open('xb') as output:shutil.copyfileobj(response,output,1024*1024)
        part.replace(target)
    with target.open('rb') as source:actual=hashlib.file_digest(source,'sha256').hexdigest()
    if actual!=item['sha256']:raise ValueError('LibreOffice hash mismatch: '+item['name']+' '+actual)
    records.append(dict(item,bytes=target.stat().st_size,file=str(target)))
(EVIDENCE/'inputs.json').write_text(json.dumps(records,indent=2)+'\n')
print(json.dumps(records,indent=2))
