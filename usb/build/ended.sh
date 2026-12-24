#!/bin/sh
# Runs when the program has ended. If it did not end as it should, the screen would stay without a word.
[ "$SERVICE_RESULT" = success ] && exit 0
if grep -q 'pcmieru\.mode=erase' "${1:-/proc/cmdline}"; then
    text='If a drive was being erased, treat it as not erased. It may still be erasing. Do not turn the power off now.
If a drive asks for a password afterwards, it is: pcmieru'
else
    text='To turn this PC off, hold its power button.'
fi
text="
The program ended unexpectedly.
$text"
echo "$text"
[ -n "$1" ] || echo "$text" | dd of=/dev/ttyS0 oflag=nonblock,noctty conv=notrunc 2>/dev/null
exit 0
