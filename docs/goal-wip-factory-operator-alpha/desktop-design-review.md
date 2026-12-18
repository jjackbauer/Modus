# Fluxos entre atores da fábrica desktop

## Linha de base b196d20

O operador aprova o contrato. O host despacha o designer e guarda uma orientação visual para a implementação. Os arquitetos existem no catálogo, mas não participam desse despacho.

```mermaid
flowchart TD
  O[Operador] --> C[Contrato aprovado]
  C --> D[Designer UI/UX]
  D -->|Briefing| I[Agente de implementação]
  I --> R[Revisão do candidato]
  R -->|Falha| F[Diagnóstico]
  F -->|Auditoria visual recorrente| D2[Designer UI/UX]
  D2 -->|Hipótese| I
  F -->|Outros reparos| I
  R -->|Aprovado| E[Entrega Windows]
  E --> L[Verificação Linux]
```

## Sistema de design obrigatório

O designer entrega o sistema de design junto com as duas telas. O host valida seis cores semânticas, escalas crescentes de tipografia e espaçamento, regras para cinco componentes e seis estados de interação. O contraste mínimo é de 4,5 para texto e erro sobre a superfície e texto sobre o destaque, e de 3 para foco sobre a superfície.

Os dois arquitetos e os dois gerentes avaliam o sistema e as telas na mesma versão. O executor deve centralizar os tokens e as regras em definições Rust reutilizáveis. O artefato de CI inclui `design-system.json` com o número da rodada e o digest do projeto. Uma aprovação do protocolo anterior não libera a edição.

## Revisão do projeto antes da implementação

```mermaid
flowchart TD
  O[Operador] --> C[Contrato aprovado]
  C --> H[Host da fábrica]
  H --> D[Designer UI/UX]
  D --> P[Sistema de design e telas versionados]
  P --> G{Esquema e geometria válidos?}
  G -->|Sim| T[Arquiteto tático]
  G -->|Sim| S[Arquiteto estratégico]
  G -->|Sim| M[Gerente de entrega]
  G -->|Sim| L1[Gerente de release]
  M --> B{Quatro pareceres aprovam ambos?}
  L1 --> B
  T --> B
  S --> B
  G -->|Não| F[Host reúne correções]
  B -->|Não| F
  F -->|Ainda há rodadas| D
  F -->|Quarta tentativa rejeitada| X[Implementação bloqueada]
  B -->|Sim| A[Projeto aprovado e fixado]
  A --> I[Agente de implementação]
  I --> V[Revisão e testes]
  V -->|Falha| R[Diagnóstico e reparo]
  R -->|Mesmo projeto aprovado| I
  V -->|Aprovado| W[Entrega Windows]
  W --> L[Verificação Linux]
```

Os quatro pareceres são independentes. O host chama os revisores em sequência, sem revelar decisões anteriores da rodada. Cada revisor decide separadamente sobre o sistema de design e as telas. As oito decisões devem ser favoráveis na mesma versão. Uma rejeição exige nova revisão completa. Nenhum parecer autoriza edição direta, merge ou release.

| Ator | Responsabilidade |
| --- | --- |
| Designer UI/UX | Definir regiões da lista e do editor, paleta, tipografia, espaçamento, linhas, estados, teclado e critérios mensuráveis |
| Arquiteto tático | Verificar geometria, viabilidade no toolkit nativo, foco e transições |
| Arquiteto estratégico | Avaliar hierarquia, consistência, contraste, acessibilidade e cobertura dos estados |
| Gerente de entrega | Conferir escopo, cobertura dos fluxos e critérios mensuráveis para implementação |
| Gerente de release | Conferir critérios verificáveis nas duas plataformas, estados críticos e recuperação de erros |
| Host | Validar regiões, vincular pareceres ao digest, limitar rodadas e impedir edição sem consenso |
| Implementação | Seguir o projeto fixado em cada tentativa e conferir os critérios no código |

O host armazena cada rodada em `control/desktop-design`. O artefato de CI inclui os registros `design-*.json` e o resumo em `trial.json`. O identificador considera item de trabalho, requisitos, expectativas e versão do protocolo. Uma nova revisão invalida o uso de pareceres da versão anterior.

A aprovação cobre o projeto. Os testes nativos verificam comportamento. Ainda não há comparação automática dos pixels do executável com o projeto aprovado.
