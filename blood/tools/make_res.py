"""Scrive assets/SnapBlood.res (icona, manifesto, versione); tools/Build.ps1 lo mette nell'exe. Da rifare se cambia la versione o l'icona."""
import struct, re, pathlib
root = pathlib.Path(__file__).resolve().parent.parent
version = re.search(r'version: "([\d.]+)"', (root / 'package.blood').read_text('utf8')).group(1)
v = [int(x) for x in version.split('.')] + [0]

def align(b): return b + b'\0' * (-len(b) % 4)
def res(kind, name, data, lang=0):
    head = struct.pack('<HHHH', 0xFFFF, kind, 0xFFFF, name) + struct.pack('<IHHII', 0, 0x1030, lang, 0, 0)
    return align(struct.pack('<II', len(data), len(head) + 8) + head + data)

ico = (root / 'assets/SnapBlood.ico').read_bytes()
out = struct.pack('<II', 0, 32) + struct.pack('<HHHH', 0xFFFF, 0, 0xFFFF, 0) + b'\0' * 16
count = struct.unpack_from('<H', ico, 4)[0]
group = struct.pack('<HHH', 0, 1, count)
for i in range(count):
    w, h, c, r, planes, bits, size, at = struct.unpack_from('<BBBBHHII', ico, 6 + 16 * i)
    out += res(3, i + 1, ico[at:at + size])
    group += struct.pack('<BBBBHHIH', w, h, c, r, planes, bits, size, i + 1)
out += res(14, 1, group)

manifest = f'''<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <assemblyIdentity version="{'.'.join(map(str, v))}" name="SnapBlood"/>
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3"><security><requestedPrivileges><requestedExecutionLevel level="asInvoker" uiAccess="false"/></requestedPrivileges></security></trustInfo>
  <dependency><dependentAssembly><assemblyIdentity type="win32" name="Microsoft.Windows.Common-Controls" version="6.0.0.0" processorArchitecture="*" publicKeyToken="6595b64144ccf1df" language="*"/></dependentAssembly></dependency>
  <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1"><application><supportedOS Id="{{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}}"/></application></compatibility>
  <application xmlns="urn:schemas-microsoft-com:asm.v3"><windowsSettings><dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness><longPathAware xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">true</longPathAware></windowsSettings></application>
</assembly>'''
out += res(24, 1, manifest.encode())

def w(s): return s.encode('utf-16-le') + b'\0\0'
def node(key, value=b'', kind=1, children=b'', chars=None):
    body = align(b'\0' * 6 + w(key))[6:] + value
    if children: body = align(b'\0' * 6 + body)[6:] + children
    return struct.pack('<HHH', 6 + len(body), len(value) if chars is None else chars, kind) + body
def text(k, s): return align(node(k, w(s), 1, chars=len(s) + 1))
fixed = struct.pack('<13I', 0xFEEF04BD, 0x10000, v[0] << 16 | v[1], v[2] << 16 | v[3], v[0] << 16 | v[1], v[2] << 16 | v[3], 0x3F, 0, 0x40004, 1, 0, 0, 0)
strings = b''.join(text(k, s) for k, s in {
    'CompanyName': 'baleight', 'FileDescription': 'SnapBlood', 'FileVersion': '.'.join(map(str, v)), 'InternalName': 'SnapBlood.exe',
    'OriginalFilename': 'SnapBlood.exe', 'ProductName': 'SnapBlood', 'ProductVersion': version}.items())
info = align(node('StringFileInfo', children=align(node('000004b0', children=strings)))) + node('VarFileInfo', children=node('Translation', struct.pack('<HH', 0, 0x4B0), 0))
out += res(16, 1, node('VS_VERSION_INFO', fixed, 0, info))
(root / 'assets/SnapBlood.res').write_bytes(out)
print('SnapBlood.res', len(out), 'byte, versione', version)
