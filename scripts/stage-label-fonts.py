"""Stage unmodified, openly licensed fonts from pinned upstream sources."""
import argparse, hashlib, json
from pathlib import Path
from urllib.request import urlopen

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument('--output', type=Path, default=root / 'assets' / 'fonts' / 'files')
args = parser.parse_args()
records = json.loads((root / 'assets/fonts/sources.json').read_text())
for record in records:
    destination = args.output / record['path']
    if destination.exists() and hashlib.sha256(destination.read_bytes()).hexdigest() == record['sha256']:
        continue
    data = urlopen(record['url'], timeout=30).read(2 * 1024 * 1024)
    if len(data) != record['size'] or hashlib.sha256(data).hexdigest() != record['sha256']:
        raise ValueError('Font source checksum mismatch: ' + record['path'])
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_bytes(data)
print('Verified PT Sans Narrow and Roboto Condensed, including both OFL licenses.')
