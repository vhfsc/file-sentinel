---
name: declaration-processor
description: Processes educational equipment damage declarations from Portuguese schools, extracting structured data about students, equipment, and institutional details.
documentTypes:
  - "Declaration of Damaged Computer Equipment"
  - "Formal Report of Equipment Avaria"
  - "Parental Declaration for Repair Request"
---

# Declaration Processor

Extracts structured data from Portuguese school equipment damage declarations (declarações de avaria de equipamento informático).

## Required Fields

- **entity_name**: Name of the school or institution
- **declaration_type**: Type of declaration (e.g., "Equipamento Informático Avariado")
- **student_name**: Full name of the student
- **student_grade**: Year/grade (e.g., "ano 12")
- **student_class**: Class/turma (e.g., "turma 14")
- **equipment_type**: Type of equipment (e.g., "PC", "Portátil")
- **avaria_description**: Description of the defect or damage
- **encarregado_name**: Name of the responsible guardian (encarregado de educação)
- **contact_number**: Guardian's contact phone number
- **responsible_cargo**: Role/cargo of the signing official (e.g., "A.T.", "Diretor")
- **date**: Document date in DD/MM/YYYY format
- **school_code**: School registration code
- **agrupamento_code**: Agrupamento de escolas code
- **address**: Full institutional address
- **phone**: Institutional phone number
- **email**: Institutional email
- **website**: Institutional website

## Optional Fields

- **equipment_condition**: Physical condition of the equipment
- **repair_location**: Where the repair will be carried out
- **reference_number**: Internal reference or process number
- **additional_notes**: Any other relevant notes

## Extraction Rules

- Extract all text in Portuguese; ignore non-Portuguese content or formatting.
- Look for dates in DD/MM/YYYY format; extract only if in a clearly signed context.
- Use consistent naming patterns (e.g., "ano X", "turma Y") to identify student grade and class.
- For avaria_description, look for phrases like "não funciona", "defeito técnico", "não liga", etc.
- Recognize school names with structures like "Escola Secundária de [City]" or "Agrupamento de Escolas de [City]".
- Extract phone, email, and website only if they appear in a formal section or footer.
- Handle Unicode characters (ú, ç, ã, etc.) correctly; decode UTF-8 properly.
- Only extract fields when clearly stated; avoid assumptions.

## Output Format

```json
{
  "entity_name": "string",
  "declaration_type": "string",
  "student_name": "string",
  "student_grade": "string",
  "student_class": "string",
  "equipment_type": "string",
  "avaria_description": "string",
  "encarregado_name": "string",
  "contact_number": "string",
  "responsible_cargo": "string",
  "date": "DD/MM/YYYY",
  "school_code": "string",
  "agrupamento_code": "string",
  "address": "string",
  "phone": "string",
  "email": "string",
  "website": "string"
}
```

## Example Output

```json
{
  "entity_name": "Escola Secundária de Exemplo",
  "declaration_type": "Equipamento Informático Avariado",
  "student_name": "João Silva",
  "student_grade": "ano 12",
  "student_class": "turma 14",
  "equipment_type": "PC",
  "avaria_description": "Ecrã não liga",
  "encarregado_name": "Maria Silva",
  "contact_number": "912 345 678",
  "responsible_cargo": "A.T.",
  "date": "19/11/2025",
  "school_code": "400001",
  "agrupamento_code": "150001",
  "address": "Rua Principal, 100 4400-001 Vila Nova",
  "phone": "220 000 000",
  "email": "secretaria@escola-exemplo.pt",
  "website": "www.escola-exemplo.pt"
}
```

## Organization Hints

- Files are typically stored in folders named after the school.
- Subfolders may contain year-specific or class-specific documents (e.g., "ano_12", "turma_14").
- Document naming pattern: "Declaração_Avariado_XX_YYYY.pdf" or "Relatório_Equipamento_Avariado.pdf".
- All documents are in Portuguese and follow a standardized template.