#!/bin/bash
cd /home/claude/src && /home/claude/csc.sh -target:winexe -platform:x64 -optimize+ -unsafe -define:NETFRAMEWORK -nowarn:CS0168,CS0219,CS0414,CS0649,CS0169,CS8632 -win32res:app.res \
 -r:/usr/lib/mono/4.8-api/System.IO.Compression.dll -r:/usr/lib/mono/4.8-api/System.IO.Compression.FileSystem.dll -resource:res/rgb_ids.gz,rgb_ids.gz -resource:res/gb_layouts.gz,gb_layouts.gz -resource:res/SmbusPIIX4.bin,SmbusPIIX4.bin -resource:res/SmbusI801.bin,SmbusI801.bin -resource:res/IntelMSR.bin,IntelMSR.bin -resource:res/AMDFamily17.bin,AMDFamily17.bin -resource:res/PawnIO_setup.exe,PawnIO_setup.exe -resource:res/COPYING,PawnIO-modules-LICENSE.txt \
 -resource:res/LpcIO.bin,LibreHardwareMonitor.Resources.PawnIo.LpcIO.bin -resource:res/IsaBridgeEC.bin,LibreHardwareMonitor.Resources.PawnIo.IsaBridgeEC.bin \
 -out:../out/GameBoost.exe *.cs lhm/*.cs 2>&1 | grep -E " error " | head -20; ls -la ../out/GameBoost.exe | awk '{print $5, $6, $7, $8}'
