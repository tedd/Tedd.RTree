"""Immutable source/build provenance for rejected R30-R31 construction studies."""
import sys
sys.dont_write_bytecode = True
import archive_r26 as archive

archive.NAME = 'reproduction-20261019-r31'
archive.PARENT = 'reproduction-20261019-r29'
archive.PREFIXES = ('source-stack-scratch','library-stack-scratch','stack-scratch-',
    'source-prefix-keys','library-prefix-keys','prefix-keys-')
archive.EXACT = {'host-stack-scratch-screen','host-prefix-keys-screen'}

if __name__ == '__main__':
    archive.main()
