"""Inventory resolved NuGet packages and fail closed on unreviewed licenses.

Uses local restore metadata only; no credentials, web scraping or package execution.
Platform licenses (Windows, SQL Server, printer firmware) are documented separately.
"""
from pathlib import Path
import argparse
import hashlib
import json
import re
import shutil
import xml.etree.ElementTree as ET

ROOT=Path(__file__).resolve().parents[1]
OPEN={'MIT','Apache-2.0','BSD-2-Clause','BSD-3-Clause','ISC','Zlib','MPL-2.0','LGPL-2.1-or-later','LLVM-exception'}
VERIFIED={('s7netplus','0.20.0'):('MIT','licenses/S7netplus-0.20.0.txt','https://github.com/S7NetPlus/s7netplus/blob/v0.20.0/License.txt')}

def classify_license(text, key, version):
    # License files wrap sentences at different columns; formatting is not a license change.
    head=' '.join(text[:16000].split())
    if 'MIT License' in head and 'Permission is hereby granted, free of charge' in head:
        return 'MIT'
    if 'Apache License' in head and 'Version 2.0' in head:
        return 'Apache-2.0'
    if 'Redistribution and use in source and binary forms' in head and 'Neither the name' in head:
        return 'BSD-3-Clause'
    # Reviewed separately from the MIT managed SqlClient: this native SQL driver is
    # a no-fee Microsoft redistributable, NOT open source. Do not generalize to
    # other packages/versions or accept Microsoft's terms as an open-source license.
    if (key,version)==('microsoft.data.sqlclient.sni.runtime','7.1.0') and all(s in head for s in (
        'MICROSOFT SOFTWARE LICENSE TERMS', 'MICROSOFT.DATA.SQLCLIENT.SNI LIBRARY',
        'You may copy and distribute the object code form of the software.',
        'use the Distributable Code in your applications and not as a standalone distribution;',
        'require distributors and external end users to agree to terms that protect it at least as much as this agreement;',
        'indemnify, defend, and hold harmless Microsoft',
        'An "Excluded License"', 'The software is licensed, not sold.',
        'LIMITATION ON AND EXCLUSION OF REMEDIES AND DAMAGES.')):
        return 'LicenseRef-Microsoft-SNI-7.1.0'
    return ''

def main():
    parser=argparse.ArgumentParser();parser.add_argument('--output',required=True);args=parser.parse_args()
    output=Path(args.output);output.mkdir(parents=True,exist_ok=True)
    packages={}
    for parent in [ROOT/'src',ROOT/'tests']:
        for assets in parent.glob('*/obj/project.assets.json'):
            data=json.loads(assets.read_text(encoding='utf-8-sig'))
            folders=[Path(p) for p in data['packageFolders']]
            for key,info in data['libraries'].items():
                if info.get('type')!='package':continue
                identity,version=key.rsplit('/',1)
                folder=next((p/info['path'] for p in folders if (p/info['path']).is_dir()),None)
                if folder is None:raise ValueError('Missing restored package: '+key)
                packages[(identity.lower(),version)]=(identity,folder)
    if not packages:raise ValueError('Restore/publish the solution before collecting licenses.')
    records=[];unknown=[]
    for (key,version),(identity,folder) in sorted(packages.items()):
        if key.startswith('opcfoundation'):
            raise ValueError('Removed PLC protocol dependency returned: '+identity)
        destination=output/(identity+'-'+version);destination.mkdir(exist_ok=True)
        nuspecs=list(folder.glob('*.nuspec'))
        if len(nuspecs)!=1:raise ValueError('Expected one nuspec for '+identity)
        metadata=ET.parse(nuspecs[0]).getroot().find('{*}metadata')
        node=metadata.find('{*}license')
        declared=node.text.strip() if node is not None and node.text else ''
        expression=declared if node is not None and node.attrib.get('type')=='expression' else ''
        source='NuGet license expression';files=[]
        if not expression and (key,version) in VERIFIED:
            expression,path,source=VERIFIED[(key,version)];files.append(ROOT/path)
        elif not expression and node is not None and node.attrib.get('type')=='file':
            license_file=folder/declared
            if license_file.resolve().is_relative_to(folder.resolve()) and license_file.is_file():
                text=license_file.read_text(encoding='utf-8-sig',errors='replace')
                # Only the package's declared license document is used for detection, not unrelated notices.
                expression=classify_license(text,key,version)
                source='NuGet declared license file';files.append(license_file)
        tokens=set(re.findall(r'[A-Za-z0-9][A-Za-z0-9.+-]*',expression))-{'AND','OR','WITH'}
        open_source=bool(tokens) and tokens<=OPEN
        reviewed_sql_driver=expression=='LicenseRef-Microsoft-SNI-7.1.0' and (key,version)==('microsoft.data.sqlclient.sni.runtime','7.1.0')
        accepted=open_source or reviewed_sql_driver
        if not accepted:unknown.append(identity+'/'+version+' ('+(expression or declared or 'no license metadata')+')')
        # Preserve upstream metadata plus license/notice files alongside the inventory.
        files.append(nuspecs[0]);files.extend(p for p in folder.iterdir() if p.is_file() and re.search(r'license|notice|copying',p.name,re.I))
        hashes={}
        for path in dict.fromkeys(files):
            target=destination/path.name;shutil.copyfile(path,target);hashes[path.name]=hashlib.sha256(target.read_bytes()).hexdigest()
        records.append({'Package':identity,'Version':version,'License':expression or None,'DeclaredLicense':declared or None,
                        'Source':source,'Accepted':accepted,'AcceptedOpenSource':open_source,
                        'Category':'OpenSource' if open_source else ('FreeSqlServerRedistributable' if reviewed_sql_driver else 'ReviewRequired'),
                        'LicenseUrl':'https://www.nuget.org/packages/Microsoft.Data.SqlClient.SNI.runtime/7.1.0/License' if reviewed_sql_driver else None,
                        'Files':hashes})
    report={'SchemaVersion':1,'Scope':'Resolved NuGet packages, including transitive dependencies; platform prerequisites are separate',
            'Accepted':not unknown,'Packages':records,'ReviewRequired':unknown}
    (output/'inventory.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    for row in records:print(('PASS' if row['Accepted'] else 'REVIEW')+' LICENSE '+row['Package']+'/'+row['Version']+': '+str(row['License'])+' ['+row['Category']+']')
    if unknown:raise SystemExit('Unreviewed package licenses block publication: '+'; '.join(unknown))
    print('PASS: '+str(len(records))+' resolved packages reviewed; open-source packages and the explicitly identified free SQL driver; notices saved.')

if __name__=='__main__':main()
