using LAFConfigurator.Models;
using System.Collections.Generic;
using System.Linq;
using LAFConfigurator.Services.Infrastructure;

namespace LAFConfigurator.Services
{
    public class ConfigurationValidator
    {
        public List<string> Validate(MachineConfiguration config)
        {
            LoggerService.Log("ConfigurationValidator", "Validating machine configuration");
            var errors = new List<string>();

            errors.AddRange(ValidateGeneral(config));
            errors.AddRange(ValidateMachine(config));
            errors.AddRange(ValidateDimensions(config));
            errors.AddRange(ValidateExhaust(config));
            errors.AddRange(ValidateWashCycle(config));
            errors.AddRange(ValidateFilters(config));
            errors.AddRange(ValidateUtility(config));

            return errors;
        }

        private List<string> ValidateGeneral(MachineConfiguration config)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(config.WorkOrderNumber))
            {
                errors.Add("Work order number is required.");
            }

            if (string.IsNullOrWhiteSpace(config.Model))
            {
                errors.Add("Model selection is required.");
            }

            if (string.IsNullOrWhiteSpace(config.ProductionDirection))
            {
                errors.Add("Production direction is required.");
            }

            if (string.IsNullOrWhiteSpace(config.InfeedMechanism))
            {
                errors.Add("Vial Infeed mechanism selection is required.");
            }
            return errors;
        }

        private List<string> ValidateMachine(MachineConfiguration config)
        {
            var errors = new List<string>();

            if (config.TankCount <= 0)
            {
                errors.Add("Number of tanks selection is required.");
            }

            if (string.IsNullOrWhiteSpace(config.ControlUnit))
            {
                errors.Add("Machine control unit selection is required.");

            }
            return errors;
        }
        private List<string> ValidateDimensions(MachineConfiguration config)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(config.CeilingHeight))
            {
                errors.Add("Ceiling height is required.");
            }

            if (string.IsNullOrWhiteSpace(config.TransportHeight))
            {
                errors.Add("Transport height is required.");
            }
            return errors;
        }

        private List<string> ValidateExhaust(MachineConfiguration config)
        {
            var errors = new List<string>();

            if (config.ExhaustBlowerFilter == null)
            {
                errors.Add("Pre-filter at exhaust blower selection is required.");
            }

            if (string.IsNullOrWhiteSpace(config.ExhaustValveType))
            {
                errors.Add("Exhaust line valve type selection is required.");
            }
            return errors;
        }


        private List<string> ValidateWashCycle(MachineConfiguration config)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(config.ThirdWashCycle))
                errors.Add("Third wash cycle selection is required.");

            return errors;
        }


        private List<string> ValidateFilters(MachineConfiguration config)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(config.RWFilter))
                errors.Add("RW Filter selection is required.");

            if (string.IsNullOrWhiteSpace(config.PWFilter))
                errors.Add("PW Filter selection is required.");

            if (string.IsNullOrWhiteSpace(config.WFIFilter))
                errors.Add("WFI Filter selection is required.");

            if (string.IsNullOrWhiteSpace(config.CompressedAirFilter))
                errors.Add("Compressed Air Filter selection is required.");

            return errors;
        }


        private List<string> ValidateUtility(MachineConfiguration config)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(config.UtilityValveMake))
            {
                errors.Add("Utility diaphragm valve selection is required.");
            }

            if (string.IsNullOrWhiteSpace(config.FilterHousingMake))
            {
                errors.Add("Filter housing selection is required.");
            }

            return errors;
        }

        public List<string> ValidateChangePartPrerequisites(MachineConfiguration config)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(config.WorkOrderNumber))
                errors.Add("Work Order");

            if (string.IsNullOrWhiteSpace(config.Machine))
                errors.Add("Machine");

            if (string.IsNullOrWhiteSpace(config.Model))
                errors.Add("Model");

            if (string.IsNullOrWhiteSpace(config.ProductionDirection))
                errors.Add("Production Direction");

            if (string.IsNullOrWhiteSpace(config.InfeedMechanism))
                errors.Add("Vial Feed Mechanism");

            return errors;
        }
    }
}