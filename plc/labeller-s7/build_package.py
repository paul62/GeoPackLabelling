"""Build the native S7 sources, wire layout and optional SCL archive."""
import argparse
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo
import json,re,zlib
ROOT=Path(__file__).resolve().parent
SCL_VERSION = '4.3'

def members(text,name):
    body=re.search(r'TYPE "'+name+r'".*?STRUCT(.*?)END_STRUCT;',text,re.S).group(1)
    return re.findall(r'^\s*(\w+)\s*:\s*([\w]+(?:\[\d+\])?)',body,re.M)

def versioned_source(relative_path):
    path = ROOT / relative_path
    original = path.read_text(encoding='utf-8-sig')
    source, count = re.subn(r'^(VERSION[ \t]*:[ \t]*)\d+\.\d+(?=[ \t]*$)',
                           lambda match: match[1] + SCL_VERSION, original, flags=re.M)
    if not count:
        raise ValueError(f'Missing TIA block version in {relative_path}')
    if source != original:
        path.write_text(source, encoding='utf-8-sig')
    return source

def write_archive(directory, sources):
    directory.mkdir(parents=True, exist_ok=True)
    archive_path = directory / f'PackLabelling-PLC-S7-v{SCL_VERSION}-SCL.zip'
    with ZipFile(archive_path, 'w') as archive:
        for name, source in sources.items():
            path = Path(name)
            entry = path.with_name(f'{path.stem}-v{SCL_VERSION}{path.suffix}').as_posix()
            archive.writestr(ZipInfo(entry), source.encode('utf-8-sig'), compress_type=ZIP_DEFLATED)
    print('Created', archive_path)

def build(archive_directory=None):
    types=versioned_source('source/01_Types.scl')
    structures=[];root_offset=28
    for name in ['HMI_SET','HMI_CMD','HMI_STS','HMI_DIAG']:
        byte=bit=0;fields=[]
        for field,typ in members(types,'UDT_LABELLER_'+name):
            if typ=='Bool':
                fields.append({'Name':field,'SclType':typ,'Offset':byte,'Bit':bit,'Size':1})
                bit+=1
                if bit==8:byte+=1;bit=0
            else:
                if bit:byte+=1;bit=0
                size={'USInt':1,'UInt':2,'DInt':4,'UDInt':4,'WString[64]':132}[typ]
                if size>1 and byte%2:byte+=1
                fields.append({'Name':field,'SclType':typ,'Offset':byte,'Bit':0,'Size':size});byte+=size
        if bit:byte+=1
        if byte%2:byte+=1
        structures.append({'Name':name,'Offset':root_offset,'Size':byte,'Fields':fields});root_offset+=byte
    # The optional CPU LED flags occupy existing padding and default to unknown on older PLCs.
    optional={'CpuErrorKnown','CpuErrorActive','CpuRunKnown','CpuRunActive'}
    required=[{**s,'Fields':[f for f in s['Fields'] if f['Name'] not in optional]} for s in structures]
    canonical=json.dumps(required,ensure_ascii=True,separators=(',',':')).encode()
    signature=zlib.crc32(canonical)
    contract={'Version':2,'Magic':0x504C5337,'LayoutCrc':signature,'HeaderBytes':28,'TotalBytes':root_offset,'Structures':structures}
    (ROOT/'s7-contract.json').write_text(json.dumps(contract,indent=2)+'\n',encoding='utf-8')
    rows=['Structure\tField\tType\tDB byte offset\tBit\tBytes']
    for s in structures:
        for f in s['Fields']:rows.append(f"{s['Name']}\t{f['Name']}\t{f['SclType']}\t{s['Offset']+f['Offset']}\t{f['Bit']}\t{f['Size']}")
    (ROOT/'s7-offsets.tsv').write_text('\n'.join(rows)+'\n',encoding='utf-8-sig')

    interface=versioned_source('source/03_Interface.scl')
    values={'LayoutCrc':signature,**{s['Name']+'_Bytes':s['Size'] for s in structures}}
    for name,value in values.items():
        interface,count=re.subn(r'('+name+r' : UDInt := UDINT#)\d+',lambda m:m[1]+str(value),interface,count=1)
        if count!=1:raise ValueError('Missing interface header: '+name)
    (ROOT/'source/03_Interface.scl').write_text(interface,encoding='utf-8-sig')
    boundary=interface.index('DATA_BLOCK "DB_LABELLER_INSTANCE"')
    fb=versioned_source('source/02_FB_LABELLER.scl')
    full='// PackLabelling S7-1200 V4.4/V4.5/V4.6. S7/PUT-GET.\n'+types+'\n'+interface[:boundary]+fb+'\n'+interface[boundary:]
    (ROOT/'Labeller_S7_V44_V45_V46.scl').write_text(full,encoding='utf-8-sig')
    # Both machines use the same wire contract and state machine.
    winder=versioned_source('winder/FB_WinderExchange.scl')
    palletizer_source=winder.replace('FUNCTION_BLOCK "FB_WinderExchange"',
        'FUNCTION_BLOCK "FB_PalletizerExchange"',1)
    palletizer=ROOT/'palletizer/FB_PalletizerExchange.scl'
    palletizer.parent.mkdir(exist_ok=True)
    palletizer.write_text(palletizer_source,encoding='utf-8-sig')
    print('Generated native S7 source and layout:',[(s['Name'],s['Offset'],s['Size']) for s in structures])

    if archive_directory is not None:
        write_archive(archive_directory, {
            '01_Types.scl': types,
            '02_FB_LABELLER.scl': fb,
            'DB_Interface.scl': interface[:boundary].rstrip() + '\n',
            'ApplicatorExample.scl': interface[boundary:],
            'winder/FB_WinderExchange.scl': winder,
            'palletizer/FB_PalletizerExchange.scl': palletizer_source,
        })

if __name__=='__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--archive', type=Path, metavar='DIRECTORY', help='write the versioned SCL archive here')
    build(parser.parse_args().archive)

