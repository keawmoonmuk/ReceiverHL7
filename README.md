# ReceiverHL7Api - HL7 Receiver & Hospital Forwarder

โปรเจคนี้เป็น ASP.NET Core Web API สำหรับรับข้อมูล HL7 จากเครื่อง Central Monitor / InforwareG ผ่าน TCP/IP แล้วแปลงข้อมูลให้อยู่ในรูปแบบที่ระบบโรงพยาบาลกำหนด จากนั้นส่งต่อไปยัง Hospital API

## ภาพรวมการทำงาน

```text
Central Monitor / InforwareG
        |
        | TCP/IP HL7, MLLP framing
        v
ReceiverHL7Api TCP Listener :8888
        |
        | Parse MSH, PID, PV1, OBR, OBX
        v
Save raw HL7 + extract vital signs
        |
        | Build hospital HL7 format
        v
POST Hospital API
        |
        +-- HTTP 200      -> datasuccess/Bed X/
        +-- non-200/error -> errorHL7/Bed X/
        |
        v
Send ACK back to InforwareG
```

ข้อมูลจาก monitor จะถูกเก็บเป็นไฟล์ทุกขั้น เพื่อใช้ตรวจสอบย้อนหลังว่าเครื่องไหน/เตียงไหนส่งข้อมูลมา และส่งเข้าโรงพยาบาลสำเร็จหรือไม่

## Technology

- .NET 9
- ASP.NET Core Web API
- TCP Listener สำหรับรับ HL7
- HTTP Client สำหรับส่งข้อมูลไป Hospital API
- File-based audit log สำหรับ incoming/success/error

## โครงสร้างโปรเจค

```text
ReceiverHL7Api/
├── Program.cs
├── appsettings.json
├── appsettings.Development.json
├── ReceiverHL7Api.csproj
├── Controllers/
│   └── HL7Controller.cs
├── Models/
│   ├── HL7Message.cs
│   └── HospitalApiRequest.cs
├── Services/
│   ├── HL7ReceiverService.cs
│   └── HL7ForwarderService.cs
├── Helpers/
│   └── LogHelper.cs
├── incommingHL7/
├── deviceData/
├── datasuccess/
└── errorHL7/
```

## ไฟล์และ Service สำคัญ

### Program.cs

เป็น entry point ของระบบ ทำหน้าที่:

- register controller และ Swagger
- register `HL7ReceiverService`
- register `HL7ForwarderService`
- start TCP Listener ตอน application เริ่มทำงาน

### Services/HL7ReceiverService.cs

เป็น service หลักฝั่งรับข้อมูลจาก Central Monitor / InforwareG

หน้าที่หลัก:

- เปิด TCP Listener ตาม `HL7Listener:Port`
- รับ HL7 ผ่าน TCP stream
- ตรวจจบ message ด้วย MLLP end marker `\x1C`
- parse HL7 เป็น `HL7Message`
- ดึง HN จาก `PID`
- ดึงเลขเตียงจาก `PV1`
- ดึง vital signs จาก `OBX`
- save raw HL7 ลง `incommingHL7/Bed X/`
- save copy ลง `deviceData/Bed X/`
- เรียก `HL7ForwarderService` เพื่อส่งข้อมูลเข้าโรงพยาบาล
- save ผลลัพธ์ลง `datasuccess/Bed X/` หรือ `errorHL7/Bed X/`
- ส่ง HL7 ACK กลับไปยัง InforwareG

### Services/HL7ForwarderService.cs

เป็น service ฝั่งส่งข้อมูลเข้า Hospital API

หน้าที่หลัก:

- รับ HN, patient name, vital signs และ timestamp จาก `HL7ReceiverService`
- build HL7 message ใหม่ตาม format โรงพยาบาล
- สร้าง request JSON:

```json
{
  "data": "HL7 message",
  "digest": "12345"
}
```

- POST ไปยัง `HospitalApi:Url`
- ถ้า response เป็น HTTP 200 จะถือว่าส่งสำเร็จ
- ถ้า response ไม่ใช่ HTTP 200 หรือเกิด exception จะถือว่าส่งไม่สำเร็จ

หมายเหตุ: ตอนนี้ `digest` ยังเป็น fixed value `"12345"` หากโรงพยาบาลต้องการ hash จริง ควรปรับให้ตรง spec อีกครั้ง

### Models/HL7Message.cs

ใช้เก็บข้อมูลที่ parse แล้วจาก HL7

ข้อมูลสำคัญ:

- `MessageType`
- `PatientId`
- `PatientName`
- `Location`
- `BedNumber`
- `ObservationTime`
- `Observations`
- `RawMessage`

### Models/HospitalApiRequest.cs

ใช้เป็น request body สำหรับส่งไป Hospital API

```csharp
public class HospitalApiRequest
{
    public string data { get; set; } = "";
    public string digest { get; set; } = "";
}
```

### Controllers/HL7Controller.cs

Controller นี้เป็น endpoint เสริมสำหรับตรวจสอบ/ดูไฟล์/ส่ง replay ไม่ใช่ช่องทางหลักในการรับ HL7 จาก monitor

Endpoints ปัจจุบัน:

```text
GET  /api/hl7/status
GET  /api/hl7/files
GET  /api/hl7/files/{filename}
POST /api/hl7/replay-incoming
```

ช่องทางรับข้อมูลจริงจาก Central Monitor คือ TCP Listener ไม่ใช่ HTTP endpoint

## Configuration

ไฟล์หลักคือ `appsettings.json`

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "AllowedHosts": "*",
  "HL7Listener": {
    "Port": 8888,
    "IncomingFolder": "incommingHL7",
    "SuccessFolder": "datasuccess",
    "ErrorFolder": "errorHL7",
    "DeviceFolder": "deviceData",
    "MaxConcurrentConnections": 10,
    "ConnectionTimeout": 30000,
    "BufferSize": 4096
  },
  "HospitalApi": {
    "Url": "http://192.168.94.116:9030/api/vsmon/update"
  }
}
```

คำอธิบาย config:

- `HL7Listener:Port` - TCP port ที่ InforwareG ส่ง HL7 เข้ามา ค่าใช้งานปัจจุบันคือ `8888`
- `IncomingFolder` - เก็บ HL7 ดิบที่รับจากเครื่อง
- `SuccessFolder` - เก็บ HL7 ที่ส่ง Hospital API สำเร็จ
- `ErrorFolder` - เก็บ HL7 ที่ส่ง Hospital API ไม่สำเร็จ
- `DeviceFolder` - เก็บ copy แยกตามเตียงเพื่อดูการเชื่อมต่อ
- `MaxConcurrentConnections` - จำนวน connection พร้อมกันสูงสุด
- `ConnectionTimeout` - timeout ของ TCP connection หน่วยเป็น milliseconds
- `BufferSize` - ขนาด buffer ตอนอ่าน TCP stream
- `HospitalApi:Url` - URL ปลายทางของระบบโรงพยาบาล

## Folder ที่ระบบสร้างและใช้งาน

### incommingHL7/

เก็บ HL7 ดิบที่รับจาก Central Monitor / InforwareG

ตัวอย่าง:

```text
incommingHL7/Bed 5/HL7_115067_20260521_121233.hl7
```

### deviceData/

เก็บสำเนาข้อมูลแยกตามเตียง เพื่อดูว่าเตียงไหนมีข้อมูลส่งเข้ามา

ตัวอย่าง:

```text
deviceData/Bed 5/Bed5_115067_20260521_121233.hl7
```

### datasuccess/

เก็บ HL7 ที่ระบบ build แล้วและส่ง Hospital API สำเร็จ

ตัวอย่าง:

```text
datasuccess/Bed 5/115067_20260521_121233.hl7
```

### errorHL7/

เก็บ HL7 ที่ระบบ build แล้วแต่ส่ง Hospital API ไม่สำเร็จ เช่นได้ HTTP 400, 500, timeout หรือ network error

ตัวอย่าง:

```text
errorHL7/Bed 8/20260521_121222.hl7
```

## Data Flow แบบละเอียด

1. Central Monitor / InforwareG เชื่อมต่อเข้ามาที่ TCP port `8888`
2. `HL7ReceiverService` อ่าน TCP stream เป็น chunk
3. ระบบสะสมข้อมูลจนเจอ HL7 end marker `\x1C`
4. ระบบ parse HL7:
   - `MSH` สำหรับ message type/control id
   - `PID` สำหรับ HN และ patient name
   - `PV1` สำหรับ location/bed
   - `OBR` สำหรับ observation time
   - `OBX` สำหรับ vital signs
5. ระบบ save raw HL7 ลง `incommingHL7/Bed X/`
6. ระบบ save copy ลง `deviceData/Bed X/`
7. ระบบดึง vital signs เช่น:
   - `NBP-S`, `NBP-SYS` = systolic BP
   - `NBP-D`, `NBP-DIA` = diastolic BP
   - `NBP-M`, `NBP-MEAN` = mean BP
   - `HR`, `NBP-R` = heart rate
   - `SPO2-%`, `SPO2`, `SpO2` = oxygen saturation
   - `SPO2-R` = pulse rate
   - `RR` = respiratory rate
8. `HL7ForwarderService` build HL7 ใหม่ตาม format โรงพยาบาล
9. ระบบ POST JSON ไป `HospitalApi:Url`
10. ถ้า Hospital API ตอบ HTTP 200:
    - save เข้า `datasuccess/Bed X/`
11. ถ้า Hospital API ตอบ non-200 หรือเกิด exception:
    - save เข้า `errorHL7/Bed X/`
12. ระบบส่ง ACK กลับไป InforwareG

## เงื่อนไขที่มักทำให้ส่งไม่สำเร็จ

จาก log การทดสอบจริง รายการที่ส่งไม่สำเร็จมักมีลักษณะนี้:

- ไม่มี HN เช่น `PID|||||`
- vital signs สำคัญว่าง เช่น HR, SpO2, BP, RR ไม่มีค่า
- Hospital API ตอบ `400 Bad Request`

ตัวอย่าง log:

```text
Patient: (no HN)
SYS: (empty)
DIAS: (empty)
SPO2: (empty)
Hospital API returned: 400 Bad Request
```

ปัจจุบันระบบยังส่ง message ไป Hospital API แม้ HN หรือ vital บางส่วนจะว่าง แล้วให้ Hospital API เป็นผู้ reject ถ้าข้อมูลไม่ครบ

แนวทางปรับปรุงในอนาคต:

- เพิ่ม validation ก่อนส่ง
- ถ้าไม่มี HN ให้เก็บเข้า `errorHL7` หรือ `ignoredHL7` โดยไม่ต้อง POST
- ถ้า vital ว่างทั้งหมด ให้ไม่ต้อง POST
- log เหตุผลชัดเจนว่า `Skipped because missing HN` หรือ `Skipped because no vital signs`

## Logging

ระบบใช้ `LogHelper` สำหรับเขียน log ทั้ง console และไฟล์

ตำแหน่ง log:

```text
%LocalAppData%/receiverhl7api-log/
```

log สำคัญที่ควรดู:

- URL Hospital API ที่โหลดจริงจาก config
- connection จากเครื่อง monitor
- TCP chunk และ HL7 message ที่รับได้
- HN, Bed, Observation count
- vital signs ที่ดึงได้
- HTTP status จาก Hospital API
- path ที่ save ลง `datasuccess` หรือ `errorHL7`

ถ้าเห็น URL เป็น `httpbin.org` แปลว่ากำลังใช้ config/build/test endpoint ผิดชุด ไม่ใช่ Hospital API จริง

## วิธีรันสำหรับทดสอบใน VS Code

เปิด terminal ที่ root project:

```powershell
cd D:\MDT\PMD\ReceiverHL7Api
```

build:

```powershell
dotnet build
```

run:

```powershell
dotnet run
```

ทดสอบ HTTP status endpoint:

```powershell
Invoke-RestMethod http://localhost:5147/api/hl7/status
```

เช็คว่า TCP port `8888` ถูกเปิดอยู่:

```powershell
netstat -ano | findstr :8888
```

## วิธี publish สำหรับนำไปรันจริง

แบบ self-contained สำหรับ Windows x64:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -o .\publish
```

copy ไฟล์ทั้งหมดใน `publish/` ไปเครื่องปลายทาง แล้วรัน:

```powershell
.\ReceiverHL7Api.exe
```

ก่อนรันจริงให้ตรวจ `appsettings.json` ในโฟลเดอร์ publish ว่า URL ถูกต้อง:

```json
"HospitalApi": {
  "Url": "http://192.168.94.116:9030/api/vsmon/update"
}
```

## Troubleshooting

### Port 8888 ถูกใช้งานอยู่

Error:

```text
Only one usage of each socket address (protocol/network address/port) is normally permitted
```

ตรวจ process ที่ใช้ port:

```powershell
netstat -ano | findstr :8888
```

ดู path ของ process:

```powershell
Get-Process -Id <PID> | Select-Object Id,ProcessName,Path
```

ถ้าเป็น instance เก่าของ `ReceiverHL7Api.exe` ให้ปิดก่อน หรือเปลี่ยน port ใน `appsettings.json` และแก้ InforwareG ให้ส่งมาที่ port ใหม่

### ส่งได้บางเตียง แต่บางเตียงได้ 400

ให้ดูว่าเตียงนั้นมี HN และ vital signs หรือไม่ ถ้า `Patient: (no HN)` หรือ vital ว่างหลายค่า โรงพยาบาลอาจ reject ด้วย `400 Bad Request`

### URL ไม่ตรงกับโรงพยาบาล

ตรวจ log ตอน startup:

```text
HospitalApi URL loaded from config: ...
```

ถ้ายังเป็น `httpbin.org` หรือ URL แปลก ให้ตรวจ:

- publish folder ที่รันจริง
- `appsettings.json` ในเครื่องปลายทาง
- environment variable เช่น `HospitalApi__Url`
- Windows Service หรือ process เก่าที่ยังรันอยู่

### Hospital API ไม่ตอบ / timeout

ตรวจ:

- network ระหว่างเครื่อง Central Monitor กับเครื่อง Hospital API
- firewall
- port `9030`
- URL ใน `HospitalApi:Url`
- response body จาก log

## ข้อควรระวัง

- log อาจมี HN หรือข้อมูลผู้ป่วย ควรจำกัดสิทธิ์การเข้าถึง log
- หากเปิด log preview ไว้มาก ไฟล์ log อาจโตเร็วในระบบที่ส่งข้อมูลถี่
- `digest` ยังเป็น fixed value `"12345"` ต้องยืนยันกับโรงพยาบาลว่าใช้งานได้จริงหรือไม่
- ตอนนี้ระบบยังไม่มี retry อัตโนมัติสำหรับไฟล์ใน `errorHL7`

## Future Improvements

- เพิ่ม validation ก่อนส่ง Hospital API
- เพิ่ม retry mechanism สำหรับ `errorHL7`
- เพิ่ม config สำหรับ cleanup แทนการ hard-code
- เพิ่ม MD5/secure digest ตาม spec โรงพยาบาล
- เพิ่ม database persistence
- เพิ่ม dashboard สำหรับดูสถานะเตียงและผลการส่ง
- เพิ่ม Windows Service installation guide
