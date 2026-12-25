"""Stage unmodified, openly licensed fonts from pinned upstream sources."""
import argparse, hashlib, json
from pathlib import Path
from urllib.request import urlopen
from urllib.error import HTTPError, URLError
from time import sleep

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument('--output', type=Path, default=root / 'assets' / 'fonts' / 'files')
args = parser.parse_args()
records = json.loads((root / 'assets/fonts/sources.json').read_text())
for record in records:
    destination = args.output / record['path']
    if destination.exists() and hashlib.sha256(destination.read_bytes()).hexdigest() == record['sha256']:
        continue
    for attempt in range(5):
        try:
            with urlopen(record['url'], timeout=30) as response:
                data = response.read(2 * 1024 * 1024)
            break
        except (URLError, TimeoutError) as error:
            if attempt == 4 or (isinstance(error, HTTPError) and error.code not in (408, 429, 500, 502, 503, 504)):
                raise
            sleep(2 ** (attempt + 1))
    if len(data) != record['size'] or hashlib.sha256(data).hexdigest() != record['sha256']:
        raise ValueError('Font source checksum mismatch: ' + record['path'])
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_bytes(data)
print('Verified PT Sans Narrow and Roboto Condensed, including both OFL licenses.')
