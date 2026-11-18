"""Build the native S7 standard-DB source and its exact byte layout."""
from pathlib import Path
import json,re,zlib
ROOT=Path(__file__).resolve().parent

def members(text,name):
    body=re.search(r'TYPE "'+name+r'".*?STRUCT(.*?)END_STRUCT;',text,re.S).group(1)
    return re.findall(r'^\s*(\w+)\s*:\s*([\w]+(?:\[\d+\])?)',body,re.M)

def build():
    types=(ROOT/'source/01_Types.scl').read_text(encoding='utf-8-sig')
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

    interface=(ROOT/'source/03_Interface.scl').read_text(encoding='utf-8-sig')
    values={'LayoutCrc':signature,**{s['Name']+'_Bytes':s['Size'] for s in structures}}
    for name,value in values.items():
        interface,count=re.subn(r'('+name+r' : UDInt := UDINT#)\d+',lambda m:m[1]+str(value),interface,count=1)
        if count!=1:raise ValueError('Missing interface header: '+name)
    (ROOT/'source/03_Interface.scl').write_text(interface,encoding='utf-8-sig')
    boundary=interface.index('DATA_BLOCK "DB_LABELLER_INSTANCE"')
    fb=(ROOT/'source/02_FB_LABELLER.scl').read_text(encoding='utf-8-sig')
    full='// PackLabelling S7-1200 V4.4/V4.5/V4.6. S7/PUT-GET.\n'+types+'\n'+interface[:boundary]+fb+'\n'+interface[boundary:]
    (ROOT/'Labeller_S7_V44_V45_V46.scl').write_text(full,encoding='utf-8-sig')
    one=interface[:interface.index('END_DATA_BLOCK')+len('END_DATA_BLOCK')]
    areas='// Assign two DIFFERENT DB numbers in TIA; configure DbNumber and PalletSide2DbNumber accordingly.\n'
    areas+='// Import common UDTs and FB_Line_S7 first. Each area has its own requests and acknowledgments.\n'
    line=(ROOT/'LineExchangeExample.scl').read_text(encoding='utf-8-sig')
    line=line[line.index('DATA_BLOCK "DB_LINE_EXCHANGE_INSTANCE"'):]
    for side in (1,2):
        areas+=one.replace('DB_LABELLER_S7',f'DB_PALLET_SIDE{side}')+'\n\n'
        areas+=line.replace('DB_LABELLER_S7',f'DB_PALLET_SIDE{side}').replace(
            'DB_LINE_EXCHANGE_INSTANCE',f'DB_PALLET_LINE_SIDE{side}_INSTANCE').replace(
            'FC_LINE_EXCHANGE_CALL',f'FC_PALLET_SIDE{side}_EXCHANGE_CALL')+'\n'
    (ROOT/'PalletLineAreas.scl').write_text(areas,encoding='utf-8-sig')
    print('Generated native S7 source and layout:',[(s['Name'],s['Offset'],s['Size']) for s in structures])

if __name__=='__main__':build()

