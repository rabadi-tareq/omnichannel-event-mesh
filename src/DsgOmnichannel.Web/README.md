# DsgOmnichannel.Web

Angular 22 front end for the omnichannel BOPIS proof of concept (zoneless change detection, signals, functional HTTP interceptor).

- **Order journey** (`/order-journey`): manage store inventory, place orders, confirm pickup or cancel, and watch each order's journey through the event mesh in real time.
- **Dashboard** (`/`): latest order status from the real-time stream.

## Run

```bash
npm install
ng serve        # http://localhost:4200, proxies /api and /hubs to https://localhost:7156 (proxy.conf.json)
```

The API (`src/DsgOmnichannel.Api`) and Worker (`src/DsgOmnichannel.Worker`) must be running, with SQL Server and RabbitMQ up (`docker-compose up -d`).

In Development the app fetches a JWT from `POST /api/auth/token` and attaches it to API calls.

## Build

```bash
npx ng build --configuration=development
```
