# De tai 05 - He thong xu ly tep bat dong bo

He thong cho phep nguoi dung tai tep len, tao job xu ly nen (tao thumbnail, chuyen doi dinh dang anh, nen tep ZIP/GZIP), theo doi trang thai va tai ket qua sau xu ly.

## Kien truc he thong

```text
Client (Web UI / API) -> File API (.NET 10 :5000) -> RabbitMQ (:5672) -> Processing Worker (:5001) -> Local Storage (./storage)
                               |                                                 |
                               +------------------> PostgreSQL (:5432) <---------+
```

Cac cong nghe duoc tich hop theo dung lo trinh mon hoc:

1. **RESTful API**: `POST /files`, `POST /jobs`, `GET /jobs`, `GET /jobs/{id}`, `GET /files/{id}/result` + Swagger (`/swagger`).
2. **Realtime**: WebSocket (`/ws/jobs`) va Server-Sent Events (`/jobs/{id}/stream`, `/events/stream`).
3. **GraphQL**: HotChocolate tai `/graphql` (Query `files`, `jobs`, `jobById`, `jobStats`; Mutation `createJob`, `retryJob`; Subscription `onJobUpdated`).
4. **RPC (gRPC)**: `file_processor.proto` giua API va Worker (`InspectFile`, `ProcessSync`, `WatchProgress`) phuc vu che do `SyncRpc`.
5. **Hang doi dong bo & bat dong bo**: RabbitMQ Work Queue (`file.jobs`), Dead-Letter Queue (`file.jobs.dlq`), manual ACK va co che retry toi da 3 lan.
6. **Pub-Sub & Event-Based**: RabbitMQ Topic Exchange (`file.events`) phat su kien `job.*` cho 2 subscriber doc lap:
   - `api.realtime.events` (day trang thai xuong WebSocket/SSE/GraphQL Subscription).
   - `worker.audit.events` (luu lich su su kien vao bang `job_events`).

## Cau truc thu muc

- `src/FileProcessing.Shared`: Model (`FileItem`, `JobItem`, `JobEvent`), `AppDbContext`, `FileStorage`, `FileProcessor`, `RabbitMqClient`, `file_processor.proto`.
- `src/FileProcessing.Api`: REST Controllers, Realtime WS/SSE, GraphQL, gRPC Client, Pub-Sub listener va Web Dashboard (Bootstrap 5.3).
- `src/FileProcessing.Worker`: RabbitMQ `JobConsumerWorker`, `AuditSubscriberWorker` va gRPC Server (`FileProcessorGrpcService`).
- `tests/FileProcessing.Tests`: Unit test va Integration test bang xUnit.

## Huong dan chay

### Cach 1: Chay tron goi bang Docker Compose

```bash
docker compose up -d --build
```

Sau khi khoi dong:
- Web Dashboard: http://localhost:5000
- Swagger UI: http://localhost:5000/swagger
- GraphQL IDE: http://localhost:5000/graphql
- RabbitMQ Management: http://localhost:15672 (`guest` / `guest`)

### Cach 2: Chay cuc bo (.NET 10 SDK)

1. Khoi dong PostgreSQL va RabbitMQ:
   ```bash
   docker compose up -d postgres rabbitmq
   ```
2. Chay Worker:
   ```bash
   dotnet run --project src/FileProcessing.Worker
   ```
3. Chay API:
   ```bash
   dotnet run --project src/FileProcessing.Api --urls http://localhost:5000
   ```

## Kiem thu tu dong

```bash
dotnet test FileProcessing.sln
```

## Vi du goi REST API

```bash
# 1. Upload tep
curl -X POST http://localhost:5000/files -F "file=@sample.png"

# 2. Tao job tao thumbnail (bat dong bo qua RabbitMQ)
curl -X POST http://localhost:5000/jobs \
  -H "Content-Type: application/json" \
  -d '{"fileId":"<FILE_ID>","operationType":"Thumbnail","executionMode":"AsyncQueue","parameters":{"width":200,"height":200}}'

# 3. Tra cuu trang thai job
curl http://localhost:5000/jobs/<JOB_ID>

# 4. Tai tep ket qua
curl -o result.png http://localhost:5000/files/<FILE_ID>/result
```
