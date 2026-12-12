FROM golang:1.25-alpine AS builder

WORKDIR /src

COPY go.mod go.sum ./
RUN go mod download
COPY Uptime-Daddy ./Uptime-Daddy

RUN --mount=type=cache,target=/root/.cache/go-build CGO_ENABLED=0 GOOS=linux go build -p 4 -o /out/server ./Uptime-Daddy/cmd/server
RUN --mount=type=cache,target=/root/.cache/go-build CGO_ENABLED=0 GOOS=linux go build -p 4 -o /out/discord-worker ./Uptime-Daddy/cmd/discord-worker

FROM alpine:3.21

WORKDIR /app

COPY --from=builder /out/server ./server
COPY --from=builder /out/discord-worker ./discord-worker

EXPOSE 6969

CMD ["./server"]
