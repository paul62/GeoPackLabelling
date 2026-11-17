"""Create a clean Visual Studio source ZIP from an exact Git revision."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

REPOSITORY=Path(__file__).resolve().parents[1]

def run(*args,cwd=REPOSITORY):
    subprocess.run(args,cwd=cwd,check=True)

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--commit',default='HEAD')
    parser.add_argument('--output',type=Path,default=REPOSITORY/'artifacts'/'Source')
    parser.add_argument('--dotnet',default='dotnet')
    parser.add_argument('--build',action='store_true')
    args=parser.parse_args()
    commit=subprocess.check_output(['git','rev-parse','--verify',args.commit+'^{commit}'],cwd=REPOSITORY,text=True).strip()
    if not re.fullmatch('[0-9a-f]{40}',commit):raise ValueError('Expected a full Git commit SHA.')
    args.output.mkdir(parents=True,exist_ok=True)
    output=args.output.resolve()/('PackLabelling-VisualStudio-'+commit[:12]+'.zip')
    with tempfile.TemporaryDirectory(prefix='PackLabelling-VS-') as temporary:
        # Windows TEMP may use an 8.3 alias; normalize the boundary before comparison.
        temp=Path(temporary).resolve();root=temp/'PackLabelling';root.mkdir();root=root.resolve()
        base=temp/'source.zip'
        run('git','archive','--format=zip','--output='+str(base),commit)
        with zipfile.ZipFile(base) as source:
            original=[n for n in source.namelist() if not n.endswith('/')]
            for name in original:
                if not (root/name).resolve().is_relative_to(root):raise ValueError('Unsafe archive path: '+name)
            source.extractall(root)
        run(args.dotnet,'new','sln','--name','PackLabelling','--format','sln',cwd=root)
        projects=sorted(str(p.relative_to(root)).replace('\\','/') for folder in ['src','tests'] for p in (root/folder).rglob('*.csproj'))
        if not projects:raise ValueError('No C# projects found.')
        run(args.dotnet,'sln','PackLabelling.sln','add',*projects,cwd=root)
        (root/'README-VISUAL-STUDIO.md').write_text((REPOSITORY/'docs/visual-studio-source.md').read_text(encoding='utf-8'),encoding='utf-8')
        (root/'SOURCE-COMMIT.txt').write_text('Source commit: '+commit+'\nRepository: https://github.com/paul62/PackLabelling-CSharp\nArchive-only additions: classic solution, VS workload/debug profiles, instructions, provenance manifest and verified OFL font resources. Program sources are unchanged.\n',encoding='utf-8')
        (root/'.vsconfig').write_text(json.dumps({'version':'1.0','components':['Microsoft.VisualStudio.Workload.ManagedDesktop']},indent=2)+'\n',encoding='utf-8')
        properties=root/'src/PackLabelling.WinForms/Properties';properties.mkdir(exist_ok=True)
        launch='src/PackLabelling.WinForms/Properties/launchSettings.json'
        if (root/launch).exists():raise ValueError('Do not overwrite an existing debug profile.')
        (root/launch).write_text(json.dumps({'profiles':{'InterfacePreview':{'commandName':'Project','commandLineArgs':'--form-demo'},'InterfaceWithService':{'commandName':'Project'}}},indent=2)+'\n',encoding='utf-8')
        extras=['PackLabelling.sln','README-VISUAL-STUDIO.md','SOURCE-COMMIT.txt','.vsconfig',launch]
        fonts=json.loads((root/'assets/fonts/sources.json').read_text(encoding='utf-8'))
        for font in fonts:
            cached=REPOSITORY/'assets/fonts/files'/font['path'];destination=root/'assets/fonts/files'/font['path']
            if cached.exists() and hashlib.sha256(cached.read_bytes()).hexdigest()==font['sha256']:
                destination.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(cached,destination)
        run(sys.executable,str(root/'scripts/stage-label-fonts.py'),cwd=root)
        for font in fonts:
            name='assets/fonts/files/'+font['path']
            if hashlib.sha256((root/name).read_bytes()).hexdigest()!=font['sha256']:raise ValueError('Font checksum mismatch.')
            extras.append(name)
        if args.build:run(args.dotnet,'build','PackLabelling.sln','-c','Release',cwd=root)
        with zipfile.ZipFile(base) as source:
            for name in original:
                if (root/name).read_bytes()!=source.read(name):raise ValueError('Build changed a tracked source file: '+name)
        files=sorted(set(original+extras))
        for name in files:
            if any(part in {'.git','bin','obj','LocalConfig'} for part in Path(name).parts):raise ValueError('Unexpected build/local file: '+name)
        manifest={'sourceCommit':commit,'originalTrackedFiles':len(original),'archiveAddedFiles':sorted(extras),'files':{name:hashlib.sha256((root/name).read_bytes()).hexdigest() for name in files}}
        (root/'SOURCE-ARCHIVE-MANIFEST.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
        files.append('SOURCE-ARCHIVE-MANIFEST.json')
        with zipfile.ZipFile(output,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as archive:
            for name in files:archive.write(root/name,'PackLabelling/'+name)
        with zipfile.ZipFile(output) as archive:
            if archive.testzip() is not None:raise ValueError('ZIP integrity check failed.')
    with output.open('rb') as stream:digest=hashlib.file_digest(stream,'sha256').hexdigest()
    Path(str(output)+'.sha256').write_text(digest+'  '+output.name+'\n',encoding='ascii')
    print(json.dumps({'archive':str(output),'sourceCommit':commit,'projects':len(projects),'files':len(files),'sha256':digest}))

if __name__=='__main__':main()
