"""Read back a prepared release, its ZIP and unchanged original source hashes."""
import hashlib, json, shutil, sys, zipfile
from pathlib import Path
from pypdf import PdfReader
from pypdf.generic import ContentStream

job, baseline, output = map(Path, sys.argv[1:4])
prepared = json.loads((job / 'prepared.json').read_text(encoding='utf-8-sig'))
request = json.loads((job / 'request.json').read_text(encoding='utf-8-sig'))
pdf, archive = Path(prepared['Pdf']), Path(prepared['Zip'])
def sha(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest().upper()
sources = json.loads(baseline.read_text(encoding='utf-8-sig'))
changed = [name for name, value in sources.items() if not Path(name).is_file() or sha(name) != value]
assert not changed, 'Changed original sources: ' + repr(changed)
options = request['Options']
original_dst = [Path(p) for p in sources if Path(p).name.lower() == Path(options['SheetSet']).name.lower()]
assert len(original_dst) == 1
workspace = Path(request['Workspace']['Root'])
dst_relative = Path(options['SheetSet']).relative_to(workspace)
original_workspace = original_dst[0].parents[len(dst_relative.parts)-1]
changed_copy = [p for p, value in sources.items() if sha(workspace / Path(p).relative_to(original_workspace)) != value]
assert not changed_copy, 'Changed working-copy sources: ' + repr(changed_copy)
reader = PdfReader(pdf)
pages = reader.pages
assert len(pages) == prepared['PageCount'] == 11
# This KЖ1 fixture has three Word pages, five graphic pages, two VR pages and one SVR.
for index in range(3, 11):
    assert pages[index].extract_text().rstrip().endswith(str(index)), f'Missing folio on page {index+1}'
    if not request['SignalStamp'] or index >= 8:
        stream = ContentStream(pages[index]['/Contents'][-1].get_object(), reader)
        assert not ({b're', b'm', b'l', b'S', b'f', b'f*'} & {op for _, op in stream.operations}), 'Folio overlay draws a frame'
    if index >= 8:
        assert 'Сигнальный экземпляр' not in pages[index].extract_text(), 'VR/SVR must not have signal stamp'
with zipfile.ZipFile(archive) as z:
    assert z.testzip() is None, 'ZIP CRC failure'
    names = [n for n in z.namelist() if not n.endswith('/')]
    assert len(names) == len(set(names)), 'Duplicate archive paths'
    assert names and all(n.startswith('РЕД/') for n in names), 'Only editable materials belong in ZIP'
    assert not any(n.startswith('PDF/') for n in names), 'Generated PDF folder found in ZIP'
    options = request['Options']
    books = [Path(options[key]) for key in ['ExpertWorkbook', 'SummaryWorkbook', 'EstimatorWorkbook'] if options.get(key)]
    selected_entries = []
    for source in books:
        matches = [n for n in names if n.startswith('РЕД/') and Path(n).name == source.name]
        assert len(matches) == 1, (source.name, matches)
        assert z.read(matches[0]) == source.read_bytes(), source.name
        selected_entries.append(matches[0])
    book_folder = str(Path(selected_entries[0]).parent).replace('\\', '/') + '/'
    assert set(n for n in names if n.startswith(book_folder)) == set(selected_entries), 'Unexpected files in VOR folder'
    drawings = [n for n in names if n.lower().endswith('.dwg')]
    sheetsets = [n for n in names if n.lower().endswith('.dst')]
    # The standard sheet-set transmittal embeds geology into the four main DWGs.
    assert len(drawings) == 4 and len(sheetsets) == 1
    assert any(n.lower().endswith('/monochrome.ctb') for n in names)
    assert any(n.lower().endswith('.shx') for n in names)
    assert any(n.lower().endswith('.pc3') for n in names)
    assert not any(n.lower().endswith(('.bak', '.dwl', '.dwl2', '.tmp')) for n in names)
    word_files = [n for n in names if n.lower().endswith('.docx')]
    assert len(word_files) == 2 and sorted(Path(n).name[:3] for n in word_files) == ['00_', '01_']
    for n in word_files:
        originals = [Path(p) for p in sources if Path(p).name == Path(n).name]
        assert len(originals) == 1 and z.read(n) == originals[0].read_bytes(), n
    results = []
    for result in job.glob('cad-*.result.xml'):
        from xml.etree import ElementTree as ET
        root = ET.parse(result).getroot()
        assert root.get('success') == 'true', result
        results.append({'file': result.name, 'success': True, 'step': root.get('step')})
    assert len(results) == 3
    log = (job / 'release.log').read_text(encoding='utf-8-sig')
    if options['ForceGraphics']:
        assert log.index('Публикация исходной подшивки в один PDF') < log.index('Формирование комплекта исходной подшивки')
    else:
        assert 'Графика актуальна:' in log and 'Штатная команда AutoCAD: -PUBLISH' not in log
    mono = next(n for n in names if n.lower().endswith('/monochrome.ctb'))
    substitute = next(n for n in names if n.lower().endswith('/для армирования.ctb'))
    assert z.read(mono) == z.read(substitute), 'Fallback plot style differs from selected monochrome'
    report = {'page_count': len(pages), 'original_source_count': len(sources), 'changed_originals': changed,
              'working_copy_changed_sources': changed_copy, 'zip_crc_ok': True, 'zip_entries': names, 'ready_workbooks': selected_entries,
              'cad_drawings': drawings, 'cad_sheetsets': sheetsets, 'native_operations': results,
              'pdf_sha256': sha(pdf), 'zip_sha256': sha(archive), 'job': str(job),
              'folios': list(range(3,11)), 'folio_overlay_has_no_frame': True, 'generated_pdf_in_zip': False}
    for update in prepared['Updates']:
        assert sha(update['Source']) == sha(update['Target']), 'Committed output mismatch: ' + update['Target']
output.mkdir(parents=True, exist_ok=True)
shutil.copy2(pdf, output / pdf.name)
shutil.copy2(archive, output / archive.name)
shutil.copy2(job / 'release.log', output / 'release.log')
(output / 'validation.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({k: v for k, v in report.items() if k != 'zip_entries'}, ensure_ascii=False, indent=2))
