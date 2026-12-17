# Site do DunckOps

Site público do projeto (landing, primeiros passos, termos e privacidade), em pt-BR e en.
É estático: não tem login, formulários, analytics nem chamadas de API.

## Comandos

```bash
pnpm dev:site        # servidor de desenvolvimento (porta 5174, SITE_PORT altera)
pnpm build:site      # build + prerender das páginas localizadas e do sitemap
```

O prerender usa o Chromium do Playwright. Em Linux sem as bibliotecas do sistema,
rode `pnpm --filter site exec playwright install --with-deps chromium` ou use a imagem
`mcr.microsoft.com/playwright` com a mesma versão do pacote `playwright`.

## Publicação

O resultado fica em `apps/site/dist`. Qualquer host estático serve, desde que
entregue `dist/en/**/index.html` e `dist/pt-br/**/index.html` antes do fallback
para `index.html` (veja `nginx.conf`).

O site oficial (`dunckops.com`) é servido pelo GitHub Pages a partir do branch
`gh-pages`, gerado localmente (sem GitHub Actions): `pnpm site:publish` compila,
pré-renderiza e publica `dist` com `CNAME` e `404.html`. Publique só código já
commitado.

## Conteúdo

- Toda promessa precisa bater com o que o produto entrega hoje (`Docs/engines/support-matrix.md`).
- Texto novo precisa de tradução: veja [LOCALIZATION.md](LOCALIZATION.md).
- Links do projeto ficam em `src/lib/links.ts`.
