"""Generate a classic S7/PUT-GET DB from the existing UDTs; no OPC UA server."""
from pathlib import Path
import importlib.util
import json
import zlib

ROOT=Path(__file__).resolve().parent
BASE=ROOT.parent/'labeller-s71200-v44'

def build():
    spec=importlib.util.spec_from_file_location('base',BASE/'build_package.py')
    module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)
    types=(BASE/'01_Types.scl').read_text(encoding='utf-8-sig')
    structures=[];root_offset=28
    for name in ['HMI_SET','HMI_CMD','HMI_STS','HMI_DIAG']:
        byte=bit=0;fields=[]
        for field,typ in module.members(types,'UDT_LABELLER_'+name):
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
    canonical=json.dumps(structures,ensure_ascii=True,separators=(',',':')).encode()
    signature=zlib.crc32(canonical)
    contract={'Version':1,'Magic':0x504C5337,'LayoutCrc':signature,'HeaderBytes':28,'TotalBytes':root_offset,'Structures':structures}
    (ROOT/'s7-contract.json').write_text(json.dumps(contract,indent=2)+'\n',encoding='utf-8')
    rows=['Structure\tField\tType\tDB byte offset\tBit\tBytes']
    for s in structures:
        for f in s['Fields']:rows.append(f"{s['Name']}\t{f['Name']}\t{f['SclType']}\t{s['Offset']+f['Offset']}\t{f['Bit']}\t{f['Size']}")
    (ROOT/'s7-offsets.tsv').write_text('\n'.join(rows)+'\n',encoding='utf-8-sig')
    header='      TransportMagic : UDInt := UDINT#16#504C5337;\n      LayoutVersion : UDInt := UDINT#1;\n      LayoutCrc : UDInt := UDINT#'+str(signature)+';\n'
    header+=''.join(f"      {s['Name']}_Bytes : UDInt := UDINT#{s['Size']};\n" for s in structures)
    db=(BASE/'03_DataBlocks.scl').read_text(encoding='utf-8-sig')
    db=db.replace('"DB_LABELLER_OPC"','"DB_LABELLER_S7"').replace("{ S7_Optimized_Access := 'TRUE' }","{ S7_Optimized_Access := 'FALSE' }",1)
    db=db.replace('   VAR\n','   VAR\n'+header,1)
    call=(BASE/'04_CallExample.scl').read_text(encoding='utf-8-sig').replace('FC_LABELLER_CALL','FC_LABELLER_S7_CALL').replace('DB_LABELLER_OPC','DB_LABELLER_S7')
    full='// PackLabelling S7-1200 V4.4/V4.5/V4.6. Classic S7/PUT-GET. OPC UA server is not used.\n'
    full+=types+'\n'+(BASE/'02_FB_LABELLER.scl').read_text(encoding='utf-8-sig')+'\n'+db+'\n'+call
    (ROOT/'Labeller_S7_V44_V45_V46.scl').write_text(full,encoding='utf-8-sig')
    # Line bridge has the same four UDT roots; only command events are exposed, no physical outputs.
    old=(ROOT.parent/'MarkingOpcUa.scl').read_text(encoding='utf-8-sig')
    line=old[old.index('FUNCTION_BLOCK "FB_MarkingOpcUa"'):]
    line=line.replace('FB_MarkingOpcUa','FB_Line_S7').replace('"UDT_MarkingStatus"','"UDT_LABELLER_HMI_STS"')
    line=line.replace('   VAR_IN_OUT\n      Interface : "UDT_MarkingOpcUa";\n   END_VAR',
        '   VAR_INPUT\n      HMI_SET : "UDT_LABELLER_HMI_SET";\n      HMI_CMD : "UDT_LABELLER_HMI_CMD";\n   END_VAR\n   VAR_OUTPUT\n      HMI_STS : "UDT_LABELLER_HMI_STS";\n      HMI_DIAG : "UDT_LABELLER_HMI_DIAG";\n   END_VAR')
    line=line.replace('#Interface.Status','#HMI_STS').replace('#Interface.Command','#HMI_CMD')
    line=line.replace('   END_VAR\n   VAR_INPUT\n','',1)
    line=line.replace('   END_VAR\n   VAR_OUTPUT\n      CommandPulse','      CommandPulse',1)
    line=line.replace('      PreviousClock : Bool;','      PreviousClock : Bool;\n      EpochExhausted : Bool;')
    line=line.replace('         #EpochCounter := UDINT#1;','         #EpochExhausted := TRUE;')
    line=line.replace('(#EpochCounter <> UDINT#0);','(#EpochCounter <> UDINT#0) AND NOT #EpochExhausted;')
    line=line.replace('(#IncomingCode >= USINT#1) AND (#IncomingCode <= USINT#6) AND (#IncomingJob <> UDINT#0)',
        '(#IncomingCode >= USINT#4) AND (#IncomingCode <= USINT#6) AND #Current.Request AND\n            (#IncomingJob = #Current.RequestSequence) AND (#IncomingRequest = #Current.RequestSequence) AND (#IncomingJob <> UDINT#0)')
    line=line.replace('            IF NOT (#HasAccepted AND (#LastJob = #IncomingJob) AND',
        '            IF #HasAccepted AND (#IncomingJob < #LastJob) THEN\n               #CommandRejected := TRUE;\n'
        '            ELSIF #HasAccepted AND (#IncomingJob = #LastJob) AND ((#LastCode = USINT#4) OR (#LastCode = USINT#5)) THEN\n'
        '               #CommandPulse := FALSE; // A terminal result cannot be undone by delayed commands.\n'
        '            ELSIF NOT (#HasAccepted AND (#LastJob = #IncomingJob) AND')
    # Publish every status member, not just the old subset, under one STS/DIAG revision.
    members=module.members(types,'UDT_LABELLER_HMI_STS')
    derived={'ContractVersion':'UDINT#3','ProgramRunning':'#Executing','Heartbeat':'#HeartbeatCounter','RunEpoch':'#EpochCounter'}
    values={field:derived.get(field,'#Current.'+field) for field,_ in members if field!='ReadRevision'}
    start=line.index('   #Changed :=');stop=line.index('   IF #Changed THEN',start)
    changed='   #Changed :=\n      '+' OR\n      '.join(f'(#HMI_STS.{f} <> {v})' for f,v in values.items())+' OR\n      ((#HMI_STS.ReadRevision MOD UDINT#2) <> UDINT#0) OR\n      (#HMI_DIAG.InterfaceVersion <> UDINT#3);\n'
    line=line[:start]+changed+line[stop:]
    start=line.index('      #HMI_STS.ReadRevision := #Preparing;');stop=line.index('   END_IF;\nEND_FUNCTION_BLOCK',start)
    publication='      #HMI_STS.ReadRevision := #Preparing;\n      #HMI_DIAG.ReadRevision := #Preparing;\n'
    publication+=''.join(f'      #HMI_STS.{f} := {v};\n' for f,v in values.items())
    publication+='      #HMI_DIAG.InterfaceVersion := UDINT#3;\n      #HMI_DIAG.EpochExhausted := #EpochExhausted;\n      #HMI_DIAG.ReadRevision := #Committed;\n      #HMI_STS.ReadRevision := #Committed;\n'
    line=line[:start]+publication+line[stop:]
    (ROOT/'FB_Line_S7.scl').write_text('// Import the common UDTs first. Call this bridge once per scan; bind all four HMI roots to DB_LABELLER_S7.\n'+line.rstrip()+'\n',encoding='utf-8-sig')
    print('Generated S7 standard DB, native UDT map, applicator source and line bridge:',[(s['Name'],s['Offset'],s['Size']) for s in structures])

if __name__=='__main__':build()
