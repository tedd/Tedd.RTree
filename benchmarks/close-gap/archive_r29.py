"""Preserve R27 comparison and D28-D29 owned trace/code provenance incrementally."""
import sys
sys.dont_write_bytecode = True
import archive_r26 as archive

archive.NAME = 'reproduction-20261019-r29'
archive.PARENT = 'reproduction-20261019-r26'
archive.PREFIXES = ('stack-diagnostic-', 'stack-capture-')
archive.EXACT = {'trace-reader', 'host-specialized-high-confirmation'}
archive.EXTENSIONS = archive.EXTENSIONS | {'.nettrace'}

if __name__ == '__main__':
    archive.main()
