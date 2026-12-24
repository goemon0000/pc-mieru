"""mkslow.py <new file> <MiB>   A drive image with a mark at the start of every MiB, to see afterwards that nothing of it is left."""
import sys

MARK = b"SECRETDATA" * 400

with open(sys.argv[1], "xb") as image:
    for number in range(int(sys.argv[2])):
        image.seek(number << 20)
        image.write(MARK)
    image.truncate(int(sys.argv[2]) << 20)
