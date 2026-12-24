#!/bin/bash
# Runs inside the PC under test of "lab.sh wifi": three wireless networks made by the kernel's radio simulator, in a
# network namespace of their own, so for the program they are other devices. The fourth radio is this PC's wireless card.
#   Example 家      WPA2, password: pass #1"word    192.168.78.1
#   Example Three   WPA3 only, password: three3     192.168.79.1
#   Example Cafe    no password
set -eu
cd /m
modprobe mac80211_hwsim radios=4
sleep 2
ip netns add ap; ip netns exec ap ip link set lo up
mapfile -t phys < <(for p in /sys/class/ieee80211/*; do echo "${p##*/}"; done | sort -V)
for n in 1 2 3; do iw phy "${phys[$n]}" set netns name ap; done
base='driver=nl80211\nhw_mode=g\nrsn_pairwise=CCMP\n'
name=$(printf 'Example 家' | od -An -tx1 | tr -d ' \n')
printf "interface=wlan1\nchannel=1\n${base}ssid2=$name\nwpa=2\nwpa_key_mgmt=WPA-PSK\nwpa_passphrase=pass #1\"word\n" > 1.conf
printf "interface=wlan2\nchannel=6\n${base}ssid=Example Three\nwpa=2\nwpa_key_mgmt=SAE\nieee80211w=2\nsae_pwe=2\nsae_password=three3\n" > 2.conf
printf 'interface=wlan3\nchannel=11\ndriver=nl80211\nhw_mode=g\nssid=Example Cafe\n' > 3.conf
for n in 1 2 3; do ip netns exec ap hostapd -B "$n.conf" > "hostapd$n.log" 2>&1 || true; done
for n in 1 2; do
  ip netns exec ap ip addr add "192.168.$((77 + n)).1/24" dev "wlan$n"
  # It offers a way out and a name server as well: the program must take neither.
  printf "start 192.168.$((77 + n)).20\nend 192.168.$((77 + n)).40\ninterface wlan$n\nlease_file /m/lease$n\npidfile /m/dhcp$n.pid\nopt subnet 255.255.255.0\nopt router 192.168.$((77 + n)).1\nopt dns 192.168.$((77 + n)).1\n" > "dhcp$n.conf"
  touch "lease$n"; ip netns exec ap busybox udhcpd "dhcp$n.conf"
done
echo "PCMieru lab: wireless networks are up" > /dev/ttyS0
exec python3 /m/agent.py
