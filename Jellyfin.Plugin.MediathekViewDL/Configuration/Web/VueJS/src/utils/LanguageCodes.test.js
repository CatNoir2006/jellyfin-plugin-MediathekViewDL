import { describe, it, expect } from 'vitest'
import { splitLanguageCodes, joinLanguageCodes } from './LanguageCodes.js'

describe('LanguageCodes', () => {
    it('splitLanguageCodes_ShouldReturnTheCodes_WhenSeparatedByCommasAndSpaces', () => {
        // Arrange
        const text = ' DEU, eng;fra  ita '
        // Act
        const codes = splitLanguageCodes(text)
        // Assert
        expect(codes).toEqual(['deu', 'eng', 'fra', 'ita'])
    })

    it('splitLanguageCodes_ShouldDropEmptyEntriesAndDuplicates', () => {
        // Arrange
        const text = 'deu,, deu ,'
        // Act
        const codes = splitLanguageCodes(text)
        // Assert
        expect(codes).toEqual(['deu'])
    })

    it('splitLanguageCodes_ShouldReturnAnEmptyList_WhenNothingIsEntered', () => {
        // Arrange / Act / Assert
        expect(splitLanguageCodes('')).toEqual([])
        expect(splitLanguageCodes('  ')).toEqual([])
        expect(splitLanguageCodes(null)).toEqual([])
    })

    it('joinLanguageCodes_ShouldShowTheStoredList', () => {
        // Arrange
        const codes = ['deu', 'eng']
        // Act
        const text = joinLanguageCodes(codes)
        // Assert
        expect(text).toBe('deu, eng')
    })

    it('joinLanguageCodes_ShouldReturnAnEmptyText_WhenNothingIsStored', () => {
        // Arrange / Act / Assert
        expect(joinLanguageCodes([])).toBe('')
        expect(joinLanguageCodes(null)).toBe('')
        expect(joinLanguageCodes(undefined)).toBe('')
    })
})
