FROM node:24-alpine AS build
WORKDIR /src
RUN npm install -g pnpm@10.33.0
COPY package.json pnpm-lock.yaml* pnpm-workspace.yaml* ./
RUN pnpm install --frozen-lockfile
COPY . .
RUN pnpm build

FROM nginx:1.30-alpine
RUN apk add --no-cache openssl
COPY --from=build /src/out /usr/share/nginx/html
COPY --from=deploy default.conf /etc/nginx/conf.d/default.conf
COPY --from=deploy listening.inc /etc/nginx/listening.inc
COPY --from=deploy --chmod=755 20-certificate.sh /docker-entrypoint.d/20-certificate.sh
