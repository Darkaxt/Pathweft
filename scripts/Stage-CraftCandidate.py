"""Adopt completed source builds into a named development core set.

Takes the pins from vendor/Craft/source-candidates.json, refreshes the notices,
dependency graphs and icons of each core, copies its verified DLL into the core
set and records everything in vendor/Office/runtime-manifest.json. It neither
publishes nor changes the installed application. Behavioural qualification is
recorded separately.
"""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

ROOT=Path(__file__).resolve().parents[1]
CORES=['wordcraft','gridcraft','deckcraft','photocraft','vectorcraft','figcraft','pdfcraft']
parser=argparse.ArgumentParser()
parser.add_argument('--engine',action='append',choices=CORES,help='Only this core; every core when omitted')
parser.add_argument('--core-set',required=True,help='Folder name below office/core-sets, for example s234-20261222; never a published one')
args=parser.parse_args()
if not re.fullmatch(r's\d+-\d{8}',args.core_set):raise ValueError('Core set name must be sNNN-YYYYMMDD')
engines=args.engine or CORES
selection=[value for engine in engines for value in ('--engine',engine)]
scratch=Path('D:/Temp/pathweft-s16')
selected=scratch/'craft-cores/adopted-metadata.json'

def script(name,*arguments):
    subprocess.run([sys.executable,'-B',str(ROOT/'scripts'/name),*map(str,arguments)],check=True)

script('Prepare-CraftOfficeDependencies.py','--sources-only','--manifest',ROOT/'vendor/Craft/source-candidates.json','--output',selected,*selection)
manifest=ROOT/'vendor/Office/runtime-manifest.json'
current=json.loads(manifest.read_text(encoding='utf-8'))
adopted={app['id']:app for app in json.loads(selected.read_text(encoding='utf-8'))['apps']}
current['apps']=[adopted.pop(app['id'],app) for app in current['apps']]+list(adopted.values())
current['status']='qualification-pending'
manifest.write_text(json.dumps(current,indent=2)+'\n',encoding='utf-8',newline='\n')
script('Stage-OfficeCoreRuntime.py','--scratch-root',scratch,'--core-root','D:/BuildCache/Pathweft/office/core-sets/'+args.core_set,'--manifest',manifest,'--cores-only',*selection)
script('Inventory-CraftCore.py','--scratch-root',scratch/'craft-cores',*selection)
script('Import-PreviewRendererIcons.py',*selection)
