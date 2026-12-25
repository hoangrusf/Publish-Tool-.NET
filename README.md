# Publish Studio

## Docker Compose chạy cùng publish .NET

Mở tab **Docker** và tick **Build Docker** (mặc định tắt; cũng là ô **Docker** cạnh nút Publish). Bỏ tick thì không gọi Docker.

1. **Chọn Compose**: chọn file chính `docker-compose.yml`, tiếp theo chọn `docker-compose.registry.yml` hoặc Cancel nếu không cần override. Thứ tự được giữ nguyên, đường dẫn được xử lý riêng từng tham số.
2. **Đọc services** để lấy service có `build` từ cấu hình Compose đã merge. Compose dùng Dockerfile, context, biến môi trường và image/tag khai báo trong source. Không sửa Dockerfile của source.
3. Tick service Docker cần build, ví dụ `admin-webapp`. Danh sách này độc lập với project .NET: có thể chọn frontend hoặc service có tên khác project. Chỉ các service Docker đã tick được gửi vào lệnh build; quan hệ build phụ thuộc vẫn theo Compose.
4. Tick **Push sau khi build thành công** nếu cần. chọn hoặc nhập **Registry push đích**, ví dụ `172.16.15.141:5000`, `registry.example.com:5443`; nhập host:port, không có `http://`, đường dẫn hay tài khoản. Để trống để giữ server từ Compose. Service phải khai báo `image`; tool giữ namespace/repository và tag. Ví dụ image nguồn `172.16.15.140:5000/axdd/admin-webapp:latest` sẽ được tag thành `172.16.15.141:5000/axdd/admin-webapp:latest` trước khi push nếu chọn server `.141`. Image nguồn được giữ lại, Compose không bị sửa. Danh sách service hiển thị image nguồn và `Push → ...` để kiểm tra đích. Server đã dùng được lưu trong lịch sử; Reset xóa lựa chọn và lịch sử. Tắt push thì image được giữ local. Tool dùng Docker login/cấu hình registry hiện có, không lưu mật khẩu registry.
5. Chọn project .NET (nếu tick **Publish .NET**) và nhấn **Publish**. Hai nhánh .NET/Docker chạy đồng thời; các service Docker chạy tuần tự để hạn chế tài nguyên. Log có tiền tố `[Docker/service]`, trạng thái build/push xuất hiện trong danh sách Docker, tổng kết có số lượng Docker thành công/lỗi.

Ví dụ lệnh tương ứng: `docker compose -f docker-compose.yml -f docker-compose.registry.yml build admin-webapp`, sau đó `docker push 172.16.15.140:5000/axdd/admin-webapp:latest` nếu bật push. Cần Docker CLI có Compose v2 và Docker Engine hoạt động. Nhấn **Hủy** dừng các tiến trình CLI .NET/Docker đang chạy; image đã build/push và kết quả .NET đã hoàn tất được giữ. Công việc đã gửi tới BuildKit/registry có thể cần thời gian để dừng ở phía Docker/server.

Mỗi lượt Publish đọc lại cấu hình Compose trước khi build để lấy image/tag hiện tại. Build lỗi sẽ không push service đó; lỗi Docker được báo độc lập với lỗi .NET. Thiết lập Compose và service đã chọn được lưu cùng phiên làm việc; Reset tất cả đưa Docker/push về tắt. Bước kiểm tra tự động chỉ giả lập build/push, không đẩy image lên registry thật.

## Deploy lên server

Tick **Deploy** (cạnh **Push sau khi build thành công**) để cập nhật container trên server ngay sau khi push. Deploy cần image đã push nên bật Deploy sẽ tự bật Push; tắt Push sẽ tắt Deploy. Với mỗi service build và push thành công, tool đăng nhập SSH và chạy lần lượt:

```sh
cd '<thư mục Compose>' && docker compose pull <service>
cd '<thư mục Compose>' && docker compose up -d --no-deps <service>
```

Cấu hình trong tab **Server deploy** (bắt buộc khi tick Deploy):

- **Địa chỉ server**, **Cổng SSH** (mặc định 22), **Username**, **Mật khẩu**.
- **Chạy docker bằng sudo** (mặc định bật): dùng khi phải `sudo su` mới chạy được docker. Tool bọc lệnh trong `sudo`, dùng mật khẩu SSH làm mật khẩu sudo và gửi qua stdin. Khi đó Docker dùng `docker login` của root. Bỏ tick nếu user có quyền docker sẵn.
- **Thư mục chứa Docker Compose trên server**: đường dẫn tuyệt đối, ví dụ `/opt/app`.
- **File Compose trên server**: để trống nếu dùng file mặc định; nhiều file cách nhau bằng `;`, theo thứ tự override.

Nhấn **Kiểm tra kết nối** để thử đăng nhập và đọc cấu hình Compose (không thay đổi server). Bước này cũng tự chạy trước mỗi lượt Publish có Deploy; nếu lỗi thì dừng trước khi publish/build. Lần đầu kết nối, tool hiện host key để xác nhận; nếu key thay đổi về sau, tool cảnh báo và hỏi lại.

Yêu cầu: server Linux có Docker Compose v2, user SSH chạy được `docker` trực tiếp hoặc qua `sudo`; tên service trên server trùng tên service build; Compose trên server trỏ đúng registry và tag vừa push. Pull lỗi thì không chạy up, container cũ được giữ nguyên. Nhấn **Hủy** khi đang deploy sẽ dừng lệnh từ xa nếu server cho phép; kiểm tra lại container nếu hủy trong lúc up.

Mật khẩu server được mã hóa bằng Windows DPAPI trong `settings.json`: chỉ tài khoản Windows hiện tại trên máy này đọc được, chép sang máy khác phải nhập lại. Mật khẩu không được ghi vào nhật ký. **Reset tất cả** xóa cả cấu hình server.

Ứng dụng WPF dành cho Windows, giao diện tiếng Việt, publish project .NET ra file ZIP hoặc thư mục riêng cho từng project.

## Khởi chạy

- Bản chạy sẵn: `artifacts/PublishStudio/ToolPublish.exe` (Windows x64, có kèm .NET runtime).
- Hoặc chạy từ source: `dotnet run --project ToolPublish.csproj` (cần .NET 10 SDK trên Windows).
- Máy sử dụng tool cần cài .NET SDK phù hợp với các project được publish. Tool dùng lệnh `dotnet` trong PATH và tôn trọng `global.json`, NuGet.config, cấu hình MSBuild của source.

## Sử dụng

1. Chọn folder source code. Tool tìm `.sln`, `.slnx` và project C#/F#/VB; bỏ qua thư mục build, thư mục ẩn và junction/symlink.
2. Chọn solution, hoặc chọn “Tất cả project trong thư mục”. Khi chọn solution, chỉ những project được khai báo trong solution xuất hiện.
3. Giữ checkbox **Publish toàn bộ**, hoặc bỏ chọn để bỏ chọn tất cả rồi tick các project cần publish. Bỏ chọn riêng một dòng sẽ cập nhật checkbox tổng mà vẫn giữ các lựa chọn khác. **Bỏ qua project test** loại và khóa checkbox của project có `IsTestProject=true` hoặc tham chiếu `Microsoft.NET.Test.Sdk`; bỏ tick tùy chọn này nếu cần xuất test (kể cả test có OutputType=Library).

   Project library hiển thị trạng thái **Thư viện**, checkbox bị khóa và không được publish riêng. Các thư viện được ứng dụng tham chiếu vẫn được `dotnet publish` đưa vào đầu ra theo cấu hình project. Bước quét chỉ đọc XML của project, `Directory.Build.props`, `Directory.Build.targets` và các import có đường dẫn cụ thể; không khởi chạy MSBuild hay tải SDK. Điều kiện MSBuild phức tạp và SDK tùy biến chỉ được nhận diện gần đúng ở bước này; khi publish vẫn dùng cấu hình MSBuild đầy đủ của source.
4. Chọn folder đầu ra, cấu hình Release/Debug, runtime đích. **Kèm .NET runtime** cần runtime cụ thể và tạo bản self-contained. Giữ **Nén ZIP** để tạo archive; bỏ chọn để xuất các file publish vào thư mục riêng cho từng project. Lựa chọn này được lưu cho lần sử dụng sau.
   **Đặt folder giống IIS**: mỗi project trong danh sách có hai ô **Folder chính** và **Folder con** (có thể nhiều cấp, ví dụ `apps\auth`). Khi không nén ZIP, các project đã đặt tên được gom vào `Publish_yyyyMMdd_HHmmss\<folder chính>\<folder con>`; chép toàn bộ nội dung bên trong folder `Publish_...` lên thư mục gốc trên IIS để ghi đè một lần. Khi nén ZIP, mỗi file ZIP chứa sẵn cấu trúc folder này. Chỉ nhập một ô cũng được; để trống cả hai thì giữ cách đặt tên mặc định. Hai project không được trùng folder. Tên folder được giữ khi Refresh, đổi solution và mở lại app.

   Tick **Dạng cây** để xem và sửa folder đầu ra theo cây thư mục của các project đã chọn: sửa tên rồi nhấn Enter. Đổi tên folder cha áp dụng cho mọi project bên trong; xóa trống tên để bỏ cấp folder đó; project chưa đặt folder nằm ở cuối cây.

   **Loại bỏ file appsettings** (mặc định tắt): không đưa `appsettings.json` và `appsettings.*.json` vào đầu ra, để giữ cấu hình đang có trên server.

   **Loại bỏ Web.config** (mặc định tắt): không đưa `Web.config` ở thư mục gốc của site vào đầu ra. `Web.config` trong thư mục con (ví dụ `Views`) vẫn được xuất vì ứng dụng cần. Bỏ tick khi triển khai site lần đầu, hoặc khi bản mới có thay đổi trong `Web.config`.

   **Chọn tác vụ** bằng hai ô cạnh nút Publish: **Publish .NET**, **Docker**, hoặc cả hai (chạy song song). Khi chỉ chọn Docker, không cần chọn project .NET hay folder đầu ra.
5. Nhấn **Publish**. Tool chạy tuần tự, cập nhật trạng thái từng project và log trực tiếp. Một project lỗi không ngăn các project tiếp theo.
6. Nhấn **Mở đầu ra** để xem kết quả, hoặc **Lưu nhật ký** để lưu nội dung log đang hiển thị.

Khi quét source, giao diện hiển thị thư mục/project đang đọc và cho phép nhấn **Hủy**. Các thư mục `bin`, `obj`, `node_modules`, `artifacts`, `packages`, `TestResults` được bỏ qua (không phân biệt hoa/thường). Danh sách đường dẫn project được giữ lại để đổi solution mà không quét lại toàn bộ cây thư mục.
Project có XML lỗi hoặc không đọc được sẽ hiển thị **Không đọc được**, khóa checkbox và ghi lý do vào nhật ký; các project còn lại vẫn được đọc tiếp.

Tên ZIP: `Project_yyyyMMdd_HHmmss_id.zip`. Khi không nén, tên thư mục là `Project_yyyyMMdd_HHmmss_id`, bên trong chứa trực tiếp các file publish. Kết quả cũ không bị ghi đè. Tool tạo thư mục staging riêng và dọn sau mỗi tác vụ; chỉ đưa ra kết quả cuối khi project hoàn tất. Hủy tác vụ dừng cả cây tiến trình `dotnet`, xóa staging và ZIP đang tạo dở, giữ các kết quả đã hoàn thành.

Thanh tiến trình thể hiện số project đã xử lý và các giai đoạn publish/đóng ZIP, không phải phần trăm chính xác của MSBuild. Giai đoạn publish có thể giữ nguyên phần trăm trong khi log vẫn cập nhật. Nhật ký hiển thị giữ khoảng 150–200 nghìn ký tự gần nhất để tránh làm chậm giao diện.

Đường dẫn đầu vào/đầu ra, solution, danh sách project, checkbox đã chọn và tùy chọn publish được tự lưu tại `%LOCALAPPDATA%/PublishStudio/settings.json`, kể cả khi chưa publish. Mở lại app sẽ khôi phục phiên đã lưu và không tự quét lại source.

Nút **Refresh** ở đầu danh sách project quét lại source, cập nhật project mới/xóa và giữ lựa chọn của các project còn tồn tại. Nút **Reset tất cả** xóa input, danh sách và đưa thiết lập về mặc định; không xóa các file đã publish. Nếu hủy Refresh, danh sách trước đó được giữ lại.

Ô **Tìm kiếm project** lọc ngay khi nhập, không phân biệt hoa/thường hoặc dấu và hỗ trợ từ khóa rời/tên viết tắt (ví dụ `auth api`). **Hiện library** và **Hiện test** mặc định tắt; bật để xem từng nhóm. Bộ lọc chỉ thay đổi danh sách hiển thị, giữ nguyên các project đã chọn. **Publish toàn bộ** áp dụng cho toàn solution theo quy tắc bỏ qua test, riêng khi đang nhập từ khóa tìm kiếm thì chỉ áp dụng cho các project đang hiện; số lượng đã chọn luôn tính cả project đang bị ẩn. Từ khóa và các tùy chọn hiển thị được lưu khi đóng/mở lại app.

Project publish thành công được tô nền xanh; project lỗi được tô nền đỏ ngay khi có kết quả. Màu và trạng thái được giữ khi khôi phục phiên trước.

Có thể di chuyển toàn bộ folder `artifacts/PublishStudio` sang máy Windows x64 khác; không chỉ sao chép riêng EXE.

## Build và kiểm tra

```powershell
dotnet build ToolPublish.csproj -c Release
dotnet run --project tests/SmokeTests.csproj -c Release
dotnet run --project tests/SessionTests/SessionTests.csproj -c Release
dotnet publish ToolPublish.csproj -c Release -r win-x64 --self-contained true -o artifacts/PublishStudio
```

Smoke test chạy publish thực tế với source tạm có dấu cách trong đường dẫn, kiểm tra discovery SLN/SLNX, nội dung ZIP, xử lý lỗi build, hủy tiến trình, hủy đóng ZIP và dọn staging.

Project đa target framework hoặc yêu cầu publish profile/thuộc tính MSBuild đặc biệt cần cấu hình trong source trước. Project .NET Framework kiểu cũ (web ASP.NET, service, exe) được publish bằng MSBuild của Visual Studio/Build Tools cài trên máy (web cần workload **ASP.NET and web development**), không áp dụng Runtime và Self-contained; web xuất như *Publish to Folder*, exe/service là toàn bộ thư mục `bin` của cấu hình đã chọn. Tool không tải package khai báo trong `packages.config`: nếu thiếu, hãy Restore NuGet trong Visual Studio trước. Tool không tự suy ra profile deploy hoặc thông tin đăng nhập kho NuGet riêng.
