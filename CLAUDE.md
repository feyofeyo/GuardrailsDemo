# CLAUDE.md

## Flujo de Git (obligatorio para cada cambio)

Nunca hacer commit directo en `main`. Para cada cambio:

1. Crear una rama desde `main` actualizado: `git switch main && git pull && git switch -c feature/<descripcion-corta>`
   (usar `fix/<...>` para correcciones).
2. Hacer el/los commit(s) en esa rama, con mensajes en español.
3. Correr `dotnet test` antes del merge; no unir si hay pruebas fallando.
4. Unir a `main` con `git merge --no-ff <rama>`.
5. Subir: `git push origin main`.
6. Borrar la rama local: `git branch -d <rama>`.

Si el usuario no pidió explícitamente hacer commit, preguntar antes de empezar este flujo.

## Proyecto

- .NET 10. Capa de guardrails para un SaaS de audio personalizado con IA. Ver `README.md`.
- Compilar y probar: `dotnet build`, `dotnet test`.
- LLM simulado por defecto. Modo real con Ollama: `Llm:Mode=Ollama` en `src/Guardrails.Api/appsettings.json`
  (modelos `llama3.2:3b` y `llama-guard3:1b`).
- TTS real con Piper: `Tts:Mode=Piper` (perfil `http-piper`). Binario y voces en `tools/piper/` (ignorado por git, ver README).
  El binario de Windows 2023 no acepta voces regeneradas para Piper 1.5 (ej. `es_MX-ald-medium`); usar `es_MX-claude-high`.
  Prueba de integración solo con `GUARDRAILS_PIPER=1`.
- Las pruebas de integración con Ollama solo corren con la variable de entorno `GUARDRAILS_OLLAMA=1` (son lentas, ~2 min en CPU).
- Las reglas regex son la primera red; `llama-guard3:1b` no distingue no-consentimiento ni incesto (los clasifica como S12,
  que se ignora). Cada evasión nueva encontrada debe agregarse como regla y como caso en `PipelineTests`.
- Política del clasificador: S12 se ignora, S3 solo manda a revisión (el 1B da falsos positivos y negativos en S3),
  S4 (menores) y el resto bloquean.
