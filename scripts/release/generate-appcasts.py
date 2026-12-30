#!/usr/bin/env python3
"""Sign final installer bytes and create separate Sparkle feeds per runtime."""
import argparse
import datetime
import email.utils
import hashlib
from html import escape
from pathlib import Path
import subprocess
import xml.etree.ElementTree as ET

NS = 'http://www.andymatuschak.org/xml-namespaces/sparkle'
ET.register_namespace('sparkle', NS)


def render_release_notes_html(notes, version):
    """把 CI 汇总的 Markdown 说明转成 WinSparkle 可直接内嵌显示的最小 HTML。"""
    lines = []
    in_list = False
    for raw in notes.splitlines():
        line = raw.strip()
        if line.startswith('### '):
            if in_list:
                lines.append('</ul>')
                in_list = False
            lines.append(f'<h2>{escape(line[4:].strip())}</h2>')
        elif line.startswith('- '):
            if not in_list:
                lines.append('<ul>')
                in_list = True
            lines.append(f'<li>{escape(line[2:].strip())}</li>')
        elif line:
            if in_list:
                lines.append('</ul>')
                in_list = False
            lines.append(f'<p>{escape(line)}</p>')
    if in_list:
        lines.append('</ul>')
    body = '\n'.join(lines) or f'<p>DbMink {escape(version)} 发布。</p>'
    return f'''<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><title>DbMink {escape(version)} 更新说明</title>
<style>body{{font-family:-apple-system,"Segoe UI","Microsoft YaHei",sans-serif;max-width:680px;margin:24px auto;padding:0 16px;color:#1f2937;line-height:1.7}}h1{{font-size:20px}}h2{{font-size:15px;margin:20px 0 8px}}li{{margin:4px 0}}p{{margin:6px 0}}</style></head>
<body><h1>DbMink {escape(version)} 更新说明</h1>{body}</body></html>
'''


def generate(directory, repository, version, signer, key_file, release_notes=None,
             output_directory=None, release_base=None, notes_base=None):
    directory = Path(directory)
    output_directory = Path(output_directory) if output_directory else directory
    output_directory.mkdir(parents=True, exist_ok=True)
    owner, repo = repository.split('/', 1)
    release_base = (release_base or f'https://github.com/{repository}/releases').rstrip('/')
    notes_base = (notes_base or f'https://{owner}.github.io/{repo}/stable').rstrip('/')
    notes_page = None
    if release_notes:
        notes_page = output_directory / f'release-notes-v{version}.html'
        notes_page.write_text(render_release_notes_html(release_notes, version), encoding='utf-8')
    assets = {
        'osx-arm64': f'DbMink-{version}-osx-arm64.dmg',
        'osx-x64': f'DbMink-{version}-osx-x64.dmg',
        'win-x64': f'DbMink-{version}-win-x64-setup.exe',
    }
    for rid, name in assets.items():
        installer = directory / name
        if not installer.is_file():
            raise FileNotFoundError(installer)
        result = subprocess.run([str(signer), '--ed-key-file', str(key_file), str(installer)],
                                check=True, capture_output=True, text=True)
        # sign_update emits XML attributes. Parse rather than guessing the signature format.
        attrs = ET.fromstring(f'<enclosure xmlns:sparkle="{NS}" {result.stdout.strip()}/>').attrib
        if not attrs.get(f'{{{NS}}}edSignature') or int(attrs['length']) != installer.stat().st_size:
            raise ValueError(f'Invalid signing output for {name}')
        root = ET.Element('rss', version='2.0')
        channel = ET.SubElement(root, 'channel')
        ET.SubElement(channel, 'title').text = f'DbMink {rid}'
        ET.SubElement(channel, 'link').text = release_base
        item = ET.SubElement(channel, 'item')
        ET.SubElement(item, 'title').text = f'DbMink {version}'
        ET.SubElement(item, 'pubDate').text = email.utils.format_datetime(datetime.datetime.now(datetime.timezone.utc))
        ET.SubElement(item, f'{{{NS}}}version').text = version
        ET.SubElement(item, f'{{{NS}}}shortVersionString').text = version
        if rid.startswith('osx'):
            ET.SubElement(item, f'{{{NS}}}minimumSystemVersion').text = '12.0'
            # Sparkle 2.9+ 才能渲染内嵌 Markdown 更新说明，未提供时标准弹窗不显示说明区域
            if release_notes:
                ET.SubElement(item, 'description', {f'{{{NS}}}format': 'markdown'}).text = release_notes
        else:
            # WinSparkle 在更新窗口内直接渲染该 HTML 说明，避免再跳转 GitHub Release 页面
            ET.SubElement(item, f'{{{NS}}}minimumSystemVersion').text = '10.0'
            notes_url = f'{notes_base}/release-notes-v{version}.html' if notes_page else f'{release_base}/tag/v{version}'
            ET.SubElement(item, f'{{{NS}}}releaseNotesLink').text = notes_url
        attrs.update(url=f'{release_base}/download/v{version}/{name}',
                     type='application/octet-stream')
        attrs[f'{{{NS}}}os'] = 'windows' if rid.startswith('win') else 'macos'
        if rid.startswith('win'):
            # /SP- 关闭 Inno 启动确认提示，静默升级无需人工点击
            attrs[f'{{{NS}}}installerArguments'] = '/SILENT /SP- /SUPPRESSMSGBOXES /NORESTART'
            # WinSparkle accepts enclosure version attributes as well as item elements.
            attrs[f'{{{NS}}}version'] = version
            attrs[f'{{{NS}}}shortVersionString'] = version
        ET.SubElement(item, 'enclosure', attrs)
        ET.indent(root)
        feed = output_directory / f'appcast-{rid}.xml'
        ET.ElementTree(root).write(feed, encoding='utf-8', xml_declaration=True)
        subprocess.run([str(signer), '--ed-key-file', str(key_file), str(feed)],
                       check=True, capture_output=True, text=True)
        subprocess.run([str(signer), '--ed-key-file', str(key_file), '--verify', str(installer),
                        attrs[f'{{{NS}}}edSignature']], check=True, capture_output=True, text=True)
        subprocess.run([str(signer), '--ed-key-file', str(key_file), '--verify', str(feed)],
                       check=True, capture_output=True, text=True)
    files = [directory / name for name in assets.values()]
    files += sorted(output_directory.glob('appcast-*.xml'))
    if notes_page is not None:
        files.append(notes_page)
    checksums = []
    for path in files:
        with path.open('rb') as stream:
            checksums.append(f'{hashlib.file_digest(stream, "sha256").hexdigest()}  {path.name}\n')
    (output_directory / 'SHA256SUMS.txt').write_text(''.join(checksums), encoding='utf-8')


if __name__ == '__main__':
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--directory', required=True)
    p.add_argument('--repository', required=True)
    p.add_argument('--version', required=True)
    p.add_argument('--signer', required=True)
    p.add_argument('--key-file', required=True)
    p.add_argument('--release-notes-file', help='Markdown release notes embedded in macOS feeds and hosted for Windows WinSparkle')
    p.add_argument('--output-directory', help='输出目录，默认与安装包目录相同')
    p.add_argument('--release-base', help='发行版页面基地址，默认 GitHub Releases')
    p.add_argument('--notes-base', help='版本说明页基地址，默认 GitHub Pages stable 目录')
    a = p.parse_args()
    notes = Path(a.release_notes_file).read_text(encoding='utf-8').strip() if a.release_notes_file else None
    generate(a.directory, a.repository, a.version, a.signer, a.key_file, notes,
             output_directory=a.output_directory, release_base=a.release_base, notes_base=a.notes_base)
