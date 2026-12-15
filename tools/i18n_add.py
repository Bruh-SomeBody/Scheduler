import subprocess,sys,re,os
here=os.path.dirname(os.path.abspath(__file__))
out=subprocess.run([sys.executable,os.path.join(here,'i18n_check.py'),'-l'],capture_output=True,cwd='D:/myprojects/Schedule_creator',env={**os.environ,'PYTHONIOENCODING':'utf-8'}).stdout.decode('utf-8').replace('\r','')
keys=[l.split('\t',1)[1] for l in out.split('\n') if re.match(r'\d+\t',l)]
en=open(sys.argv[1],encoding='utf-8').read().strip('\n').split('\n')
print(len(keys),len(en)); assert len(keys)==len(en)
for k,e in zip(keys,en): assert sorted(set(re.findall(r'\{\d',k)))==sorted(set(re.findall(r'\{\d',e))),(k,e)
p='D:/myprojects/Schedule_creator/src/ScheduleCreator.Core/Localization/Extra.tsv'
b=open(p,'rb').read(); nl='\r\n' if b'\r\n' in b else '\n'
with open(p,'ab') as f: f.write((('' if b.endswith(b'\n') else nl)+''.join(k+'\t'+e+nl for k,e in zip(keys,en))).encode('utf-8'))
