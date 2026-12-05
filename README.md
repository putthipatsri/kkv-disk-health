# KKV Disk Health

โปรแกรมตรวจสุขภาพ HDD / SSD / NVMe / แฟลชไดรฟ์ / SD card — ไฟล์ `.exe` ไฟล์เดียว ไม่ต้องติดตั้ง

**ดาวน์โหลด:** หน้า [Releases](../../releases/latest) → `KKVDiskHealth.exe` (ต้องเปิดด้วยสิทธิ์ Admin)

## ทำอะไรได้
- อ่าน SMART, คะแนนสุขภาพ %, อุณหภูมิ, ชั่วโมงใช้งาน, ข้อมูลที่เคยเขียน
- Short / Extended self-test
- สแกนผิวดิสก์ (อ่านอย่างเดียว) พร้อมกราฟความเร็ว
- ตรวจของแท้/ของปลอม (เฟิร์มแวร์, WWN, ฐานข้อมูลรุ่น)
- ทดสอบความจุจริงแบบ H2testw — ใช้เฉพาะพื้นที่ว่าง ไม่ลบไฟล์เดิม
- วัดความเร็ว Seq / 4K random
- ถอดอุปกรณ์ USB / SD อย่างปลอดภัย
- อัปเดตตัวเองผ่าน GitHub Releases

## Build
ต้องมี .NET Framework 4.x (มีใน Windows อยู่แล้ว) และวาง `smartctl.exe` (smartmontools 7.5) ไว้ในโฟลเดอร์นี้ แล้วรัน `build.ps1`

## License
smartctl มาจาก [smartmontools](https://www.smartmontools.org/) (GPL-2.0) ซึ่งฝังอยู่ในไฟล์ exe ซอร์สโค้ดของ smartmontools ดูได้ที่ https://github.com/smartmontools/smartmontools
