# SpotiFetch — Update Notes / Notas da Atualização

## SpotiFetch v1.0.2.1 — Player e interface / Player and UI

### Português

- Player aprimorado: controles refinados e avanço automático de faixas.
- Biblioteca baixada: busca, seletor de playlists e capas refinados.
- Downloads e fila: indicadores de ordenação e rolagem no tema escuro.
- Logs técnicos limitados a 1 MB, descartando as entradas mais antigas.

### English

- Improved player controls and automatic track advance.
- Refined the downloaded library search, playlist selector, and artwork display.
- Added sort indicators and dark styling to download and queue tables and scrollbars.
- Capped technical logs at 1 MB, discarding the oldest entries.

## v1.0.2 — Update Notes / Notas da Atualização

### Português

### Busca e downloads

- Adicionado suporte para links de vídeos e playlists do YouTube.
- A leitura de playlists confere a quantidade informada pelo YouTube e interrompe o processo se não conseguir reconhecer todas as faixas.
- A busca por nome exibe até 20 resultados para seleção manual, com duração, indicação de versão ao vivo e ordem por correspondência.
- O filtro de versões ao vivo continua respeitando a opção configurada pelo usuário.
- Links de mídia compatíveis tentam obter título, artista, álbum, duração e miniatura pelo yt-dlp. Se os metadados não estiverem disponíveis, o app mantém o link original para tentar o download.
- Quando o banco de cookies do Chrome está ocupado, algumas operações tentam continuar sem os cookies em vez de falhar imediatamente.
- As tags de título, artista e álbum e a capa disponível são incorporadas aos MP3s usando FFmpeg.
- A aba Downloads ganhou um filtro por música, artista e álbum, que ignora acentos e não altera nem interrompe a fila.

### Player e biblioteca

- O player confere MP3s na pasta de saída e nas subpastas em segundo plano, incluindo arquivos que não estejam no `history.json`.
- Registros existentes mantêm os metadados completos; para arquivos encontrados apenas no disco, faixa e artista são estimados pelo nome do arquivo.
- A varredura não bloqueia a interface e é limitada para evitar leituras repetidas do disco durante cada conclusão de download.
- A miniatura da mídia do Windows acompanha a faixa atual. O app usa a capa remota ou tenta extrair a imagem embutida no MP3.
- As capas usadas pelo player e pelos controles de mídia ficam em cache local para evitar downloads e extrações repetidos.

### Salvamento e estabilidade

- A fila testa a gravação na pasta configurada antes de iniciar e mantém o destino escolhido pelo usuário.
- Se o Windows recusar a gravação do arquivo final, o app informa o caminho e preserva o temporário para recuperação.
- Avisos de metadados incompletos e de problemas de armazenamento são registrados na atividade e nos logs técnicos.
- O mecanismo existente de downloads simultâneos foi mantido, incluindo o limite configurável de até 32 threads.

### Build

- `build.bat` chama `build.ps1`, aceita argumentos, configura UTF-8 e retorna o código de saída do build.
- Opção 1: publica um EXE único, mantendo FFmpeg e yt-dlp ao lado.
- Opção 2: publica a pasta completa com os arquivos soltos.
- Opção 3: baixa as dependências necessárias, incluindo SDK .NET 10, yt-dlp e FFmpeg, para a área local de build.
- Opção 4: concede permissão NTFS de modificação somente ao usuário atual para `Music\SpotiFetch Downloads`.
- A publicação usa staging e preserva a distribuição anterior se a compilação falhar. Se o repositório estiver bloqueado para gravação, o resultado vai para `Downloads\SpotiFetch`.
- O build avisa e para antes de substituir a distribuição se o SpotiFetch estiver aberto.

### Validação e observações

- Compilação Release concluída com 0 erros e 0 avisos.
- O artefato de validação foi gerado fora da distribuição; nenhum EXE de distribuição foi substituído nesta atualização.
- Não foi executado um download real durante essa validação.
- A permissão NTFS da opção 4 não altera o Acesso controlado a pastas do Defender. Se esse recurso bloquear o app, a autorização deve ser feita manualmente na Segurança do Windows.
- Capa de mídia depende de a fonte oferecer uma imagem ou de o MP3 conter capa embutida.

### English

### Search and downloads

- Added support for YouTube video and playlist links.
- Playlist loading checks the item count reported by YouTube and stops if it cannot recognize every track.
- Name-based search displays up to 20 selectable results, including duration and live-version indication, ordered by match score.
- Live-version filtering continues to follow the user’s configured preference.
- Supported media links use yt-dlp to look up title, artist, album, duration, and artwork. If metadata is unavailable, the app keeps the original link and still attempts the download.
- When Chrome’s cookie database is busy, some operations retry without browser cookies instead of failing immediately.
- Available title, artist, album tags, and cover art are embedded into MP3 files with FFmpeg.
- The Downloads tab now filters by track, artist, and album, ignores accents, and does not modify or interrupt the queue.

### Player and library

- The player scans the output folder and its subfolders for MP3 files in the background, including files missing from `history.json`.
- Existing history entries retain their full metadata; tracks found only on disk use the filename to estimate title and artist.
- Library scanning does not block the UI and is throttled to avoid repeated disk scans after every completed download.
- Windows media controls update artwork when the current track changes. The app uses remote artwork or attempts to extract the cover embedded in the MP3.
- Artwork used by the player and Windows media controls is cached locally to avoid repeated downloads and extraction.

### Saving and stability

- The queue checks that the configured output folder is writable before starting and keeps the user’s selected destination.
- If Windows blocks the final save, the app reports the path and preserves the temporary file for recovery.
- Warnings about missing metadata and storage problems are recorded in activity and technical logs.
- The existing concurrent download engine was preserved, including the configurable limit of up to 32 threads.

### Build

- `build.bat` launches `build.ps1`, accepts arguments, configures UTF-8, and returns the build exit code.
- Option 1 publishes a single EXE, with FFmpeg and yt-dlp kept alongside it.
- Option 2 publishes the complete folder with separate files.
- Option 3 downloads required dependencies, including the .NET 10 SDK, yt-dlp, and FFmpeg, to the local build area.
- Option 4 grants NTFS Modify permission only to the current user for `Music\SpotiFetch Downloads`.
- Publishing uses a staging directory and preserves the previous distribution if compilation fails. If the repository is blocked for writing, output goes to `Downloads\SpotiFetch`.
- The build stops before replacing the distribution if SpotiFetch is still running.

### Validation and notes

- Release build completed with 0 errors and 0 warnings.
- The validation artifact was generated outside the distribution; no distribution EXE was replaced in this update.
- No real download was performed during this validation.
- Option 4’s NTFS permission does not change Windows Defender Controlled Folder Access. If that feature blocks the app, allow it manually in Windows Security.
- Media artwork depends on the source providing an image or the MP3 containing embedded cover art.
