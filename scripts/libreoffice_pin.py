"""The one pin of the bundled LibreOffice: vendor/Office/libreoffice-source.json. Every LibreOffice script reads it here."""
import json
from pathlib import Path

ROOT=Path(__file__).resolve().parents[1]
PIN=json.loads((ROOT/'vendor/Office/libreoffice-source.json').read_text(encoding='utf-8'))
CACHE=Path('D:/BuildCache/Pathweft/office/libreoffice')
# Scratch of one update: cab-files and runtime (everything in the MSI).
SCRATCH=Path('D:/Temp/pathweft-libreoffice-'+PIN['version'])
RUNTIME=CACHE/('runtime-'+PIN['version'])
EVIDENCE=ROOT/'.local/evidence'/('libreoffice-'+PIN['version'])
EVIDENCE.mkdir(parents=True,exist_ok=True)
