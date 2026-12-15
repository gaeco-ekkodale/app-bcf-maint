// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { describe, expect, it } from 'vitest'
import { ApiError } from '../api/client'
import { className, elementName, eventText, friendlyError, importResultText, nodeIdOf, objectName } from './labels'

const ifc = (cls: string) => `https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/class/${cls}`

describe('labels', () => {
  it('names classes in German', () => {
    expect(className(ifc('IfcDoor'))).toBe('Tür')
    expect(className(ifc('IfcDoorGATE'))).toBe('Tür')
    expect(className('https://ibpdi.org/ontology/2.0/Building')).toBe('Gebäude')
    expect(className(ifc('IfcFlowController'))).toBe('FlowController')
    expect(className('http://data.ashrae.org/standard223#Pump')).toBe('Pump')
  })

  it('shortens names of authoring tools', () => {
    expect(elementName('TU DF 1 - Haustüre:DL - 900 x 2175:2449829')).toBe('TU DF 1 - Haustüre · DL - 900 x 2175')
    expect(elementName('Pumpe:Pumpe:12')).toBe('Pumpe')
    expect(elementName('Raum 2.14')).toBe('Raum 2.14')
    expect(objectName({ name: undefined, classification: ifc('IfcWindow') })).toBe('Fenster')
    expect(objectName(undefined)).toBe('das Gebäude')
  })

  it('finds the gaeco node of a report', () => {
    const id = '0b6f0c1e-2d5b-4a77-9a7e-3c1d2e4f5a6b'
    expect(nodeIdOf({ reference_links: ['https://example.com/x', `urn:gaeco:node:${id}`] })).toBe(id)
    expect(nodeIdOf({ reference_links: [] })).toBeUndefined()
    expect(nodeIdOf({})).toBeUndefined()
  })

  it('tells the history in German without ids', () => {
    expect(eventText({ actions: [{ type: 'topic_created' }, { type: 'status_updated', value: 'Offen' }] })).toBe('Anfrage angelegt')
    expect(eventText({ actions: [{ type: 'status_updated', value: 'Angenommen' }] })).toBe('Status: Angenommen')
    expect(eventText({ actions: [{ type: 'label_removed', value: '330' }, { type: 'priority_updated' }] })).toBe('Gewerk entfernt: 330 · Priorität geändert')
    expect(eventText({ actions: [{ type: 'viewpoint_updated', value: '9f1c…' }] })).toBe('Ansicht geändert')
    expect(importResultText('skipped')).toBe('übersprungen (schon vorhanden)')
  })

  it('explains errors in German and keeps the message as detail', () => {
    expect(friendlyError(new ApiError(400, { message: "'Durchgeführt' requires a proof document: upload it" }))).toEqual({
      title: 'Erst einen Nachweis hochladen, dann als durchgeführt melden.',
      detail: "HTTP 400: 'Durchgeführt' requires a proof document: upload it",
    })
    expect(friendlyError(new ApiError(403, { message: 'The role may not set the status' })).title).toBe('Dafür fehlt Ihrer Rolle die Berechtigung.')
    expect(friendlyError(new ApiError(503, '')).title).toMatch(/nicht erreichbar/)
    expect(friendlyError(new TypeError('Failed to fetch')).title).toMatch(/Keine Verbindung/)
  })
})
