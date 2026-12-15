"""Собирает ключи из исходников и показывает, каких переводов не хватает."""
import re,os,sys
sys.stdout.reconfigure(encoding='utf-8')
R='D:/myprojects/Schedule_creator/src/'
keys={}
def add(k,f):
    if re.search('[А-Яа-яІіЇїЄєҐґ]',k): keys.setdefault(k,f)
def un(s): return s.replace('\\"','"').replace('\\n','\n').replace('\\\\','\\')
def strings(code):
    return [un(m.group(1)) for m in re.finditer(r'"((?:[^"\\]|\\.)*)"',code)]
for dp,dn,fn in os.walk(R):
    if 'obj' in dp.split(os.sep) or 'bin' in dp.split(os.sep): continue
    for f in fn:
        p=os.path.join(dp,f)
        if f in ('SelfTest.cs',): continue
        if f.endswith('.cs'):
            s=open(p,encoding='utf-8-sig').read()
            for m in re.finditer(r'L\.(?:T|F)\(\s*"((?:[^"\\]|\\.)*)"',s): add(un(m.group(1)),f)
            if f=='Norms.cs':
                for m in re.finditer(r'new\("([^"]+)", "([^"]+)", \d',s): add(m.group(1),f); add(m.group(2),f)
            if f=='Entities.cs':
                for m in re.finditer(r'Day\w*Ru = \[([^\]]+)\]',s):
                    for k in strings(m.group(1)): add(k,f)
            if f=='MainWindow.xaml.cs':
                for m in re.finditer(r'new\("\w+", "([^"]+)"',s): add(m.group(1),f)
            if f=='HomeView.xaml.cs':
                for m in re.finditer(r'= \("([^"]+)", "([^"]+)"\)',s): add(m.group(1),f); add(m.group(2),f)
        elif f.endswith('.xaml'):
            s=open(p,encoding='utf-8-sig').read()
            for m in re.finditer(r"\{l:T '((?:[^'\\]|\\.)*)'\}",s): add(m.group(1).replace("\\'","'"),f)
tsv={}
for l in open(R+'ScheduleCreator.Core/Localization/Strings.tsv',encoding='utf-8'):
    l=l.rstrip('\n')
    if l and not l.startswith('#'):
        a=l.split('\t'); tsv[a[0].replace('\\n','\n')]=a[1:]
extra={}
for l in open(R+'ScheduleCreator.Core/Localization/Extra.tsv',encoding='utf-8'):
    l=l.rstrip('\n')
    if l and not l.startswith('#'):
        a=l.split('\t'); extra[a[0].replace('\\n','\n')]=a[1]
miss=[k for k in keys if k not in tsv and k not in extra]
ru=[k for k in miss if re.search('[ыэъё]',k) or re.search(r'\b(и|в|не может|Имя|Часов)\b',k) and not re.search('[іїєґ]',k)]
print('keys',len(keys),'missing',len(miss),'unused strings',len([k for k in tsv if k not in keys]),'unused extra',len([k for k in extra if k not in keys]))
if '-l' in sys.argv:
    for i,k in enumerate(miss): print(f"{i}\t{k!r}" if '-r' in sys.argv else f"{i}\t"+k.replace('\n','\\n'))
if '--prune' in sys.argv:
    p=R+'ScheduleCreator.Core/Localization/Strings.tsv'
    out=[l for l in open(p,encoding='utf-8').read().split('\n') if l.startswith('#') or l=='' or l.split('\t')[0].replace('\\n','\n') in keys]
    open(p,'w',encoding='utf-8',newline='\n').write('\n'.join(out))
bad=[(k,v) for k,v in list(extra.items())+[(k,v[1]) for k,v in tsv.items()]+[(k,v[0]) for k,v in tsv.items()] if sorted(set(re.findall(r'\{\d[^}]*\}',k)))!=sorted(set(re.findall(r'\{\d[^}]*\}',v))) and k in keys]
for b in bad: print('PLACEHOLDER',b)
cab=[(k,v[0]) for k,v in tsv.items() if k in keys and re.search('абінет|Каб\\.|каб\\.',v[0])]
for c in cab: print('CAB',c)
